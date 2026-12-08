using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

record EdgeRecord(
    string SystemName,
    string TargetType,
    string MemberName,
    string ActionType,
    string FilePath,
    int LineNumber,
    string CodeSnippet
);

class Program
{
    static async Task Main(string[] args)
    {
        string targetPath = args.Length > 0 ? Path.GetFullPath(args[0]) : Directory.GetParent(Directory.GetCurrentDirectory())!.FullName;
        string repoRoot = File.Exists(targetPath) ? Path.GetDirectoryName(targetPath)! : targetPath;

        var csprojFiles = Directory.GetFiles(repoRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains("EcsGraphGen", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Console.WriteLine($"Scanning {csprojFiles.Count} .csproj file(s) in: {repoRoot}");

        MSBuildLocator.RegisterDefaults();
        using var workspace = MSBuildWorkspace.Create();
        workspace.WorkspaceFailed += (s, e) => Console.WriteLine($"[MSBuild Warning] {e.Diagnostic.Message}");

        var edges = new List<EdgeRecord>();
        int totalSystemsFound = 0;

        foreach (var projPath in csprojFiles)
        {
            string fullProjPath = Path.GetFullPath(projPath);
            if (workspace.CurrentSolution.Projects.Any(p =>
                string.Equals(p.FilePath, fullProjPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Console.WriteLine($"Loading project: {Path.GetFileName(projPath)}...");
            await workspace.OpenProjectAsync(fullProjPath);
        }

        // Now iterate over ALL loaded projects in workspace.CurrentSolution
        foreach (var project in workspace.CurrentSolution.Projects)
        {
            if (project.Language != LanguageNames.CSharp) continue;
            var compilation = await project.GetCompilationAsync();
            if (compilation == null) continue;

            foreach (var tree in compilation.SyntaxTrees)
            {
                var semanticModel = compilation.GetSemanticModel(tree);
                var root = await tree.GetRootAsync();

                var systemClasses = root.DescendantNodes()
                    .OfType<ClassDeclarationSyntax>()
                    .Where(c => IsEntitySystem(semanticModel.GetDeclaredSymbol(c)));

                foreach (var sysDecl in systemClasses)
                {
                    var sysSymbol = semanticModel.GetDeclaredSymbol(sysDecl)!;
                    string sysName = sysSymbol.Name;
                    totalSystemsFound++;
                    Console.WriteLine($"  -> Found System: {sysName}");

                    // 1. Field/property writes: comp.Field = val, pos.X += 1, comp.Val++
                    foreach (var assign in sysDecl.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                    {
                        TryRecordMemberWrite(assign.Left, assign, sysName, semanticModel, repoRoot, edges);
                    }

                    foreach (var postfix in sysDecl.DescendantNodes().OfType<PostfixUnaryExpressionSyntax>())
                    {
                        if (postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression))
                            TryRecordMemberWrite(postfix.Operand, postfix, sysName, semanticModel, repoRoot, edges);
                    }

                    // 2. 'ref' local variables or 'ref' arguments to component structs
                    foreach (var refExpr in sysDecl.DescendantNodes().OfType<RefExpressionSyntax>())
                    {
                        var typeInfo = semanticModel.GetTypeInfo(refExpr.Expression).Type;
                        if (IsComponentOrStruct(typeInfo, sysSymbol))
                        {
                            AddEdge(edges, sysName, typeInfo!.Name, "(ref access)", "Ref Mutate", refExpr, repoRoot);
                        }
                    }

                    // 3. Method calls taking 'ref' arguments or common ECS mutation methods
                    foreach (var invoke in sysDecl.DescendantNodes().OfType<InvocationExpressionSyntax>())
                    {
                        var methodSymbol = semanticModel.GetSymbolInfo(invoke).Symbol as IMethodSymbol;
                        if (methodSymbol == null) continue;

                        string mName = methodSymbol.Name;
                        foreach (var arg in invoke.ArgumentList.Arguments)
                        {
                            var argType = semanticModel.GetTypeInfo(arg.Expression).Type;
                            if (!IsComponentOrStruct(argType, sysSymbol)) continue;

                            if (arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) ||
                                mName is "Dirty" or "SetComponent" or "AddComponent" or "RemoveComponent" or "EnsureComp" or "RemComp" or "Set" or "Replace" or "Modify")
                            {
                                AddEdge(edges, sysName, argType!.Name, mName, $"Call: {mName}", invoke, repoRoot);
                            }
                        }

                        if (mName is "Dirty" or "SetComponent" or "AddComponent" or "RemoveComponent" or "EnsureComp" or "RemComp" or "Set" or "Replace" or "Modify")
                        {
                            foreach (var typeArg in methodSymbol.TypeArguments)
                            {
                                if (IsComponentOrStruct(typeArg, sysSymbol))
                                    AddEdge(edges, sysName, typeArg.Name, mName, $"Call: {mName}", invoke, repoRoot);
                            }
                        }
                    }
                }
            }
        }

        var distinctEdges = edges
            .GroupBy(e => $"{e.SystemName}|{e.TargetType}|{e.FilePath}|{e.LineNumber}|{e.MemberName}")
            .Select(g => g.First())
            .ToList();

        string template = await File.ReadAllTextAsync("template.html");
        string jsonData = JsonSerializer.Serialize(distinctEdges);
        string html = template.Replace("__JSON_DATA__", jsonData);

        string outPath = Path.GetFullPath("ecs_graph.html");
        await File.WriteAllTextAsync(outPath, html);
        Console.WriteLine($"Done! Found {totalSystemsFound} system(s) and {distinctEdges.Count} modification(s). Open: {outPath}");
    }

    static bool IsEntitySystem(INamedTypeSymbol? symbol)
    {
        if (symbol == null || symbol.IsAbstract) return false;
        if (symbol.Name.EndsWith("System", StringComparison.OrdinalIgnoreCase)) return true;

        var baseType = symbol.BaseType;
        while (baseType != null)
        {
            if (baseType.Name.Contains("System", StringComparison.OrdinalIgnoreCase)) return true;
            baseType = baseType.BaseType;
        }

        return symbol.AllInterfaces.Any(i => i.Name.Contains("System", StringComparison.OrdinalIgnoreCase));
    }

    static bool IsComponentOrStruct(ITypeSymbol? type, INamedTypeSymbol currentSystem)
    {
        if (type == null || type.SpecialType != SpecialType.None) return false;
        if (SymbolEqualityComparer.Default.Equals(type, currentSystem)) return false;

        string ns = type.ContainingNamespace?.ToDisplayString() ?? "";
        if (ns.StartsWith("System") || ns.StartsWith("Microsoft")) return false;

        return type.TypeKind == TypeKind.Struct || type.Name.EndsWith("Component", StringComparison.OrdinalIgnoreCase);
    }

    static void TryRecordMemberWrite(
        ExpressionSyntax targetExpr,
        SyntaxNode statementNode,
        string sysName,
        SemanticModel model,
        string repoRoot,
        List<EdgeRecord> edges)
    {
        var symbol = model.GetSymbolInfo(targetExpr).Symbol;
        if (symbol is IFieldSymbol or IPropertySymbol)
        {
            var containingType = symbol.ContainingType;
            var sysSymbol = model.GetEnclosingSymbol(statementNode.SpanStart)?.ContainingType;
            if (sysSymbol != null && IsComponentOrStruct(containingType, sysSymbol))
            {
                AddEdge(edges, sysName, containingType.Name, symbol.Name, "Field Write", statementNode, repoRoot);
            }
        }
    }

    static void AddEdge(List<EdgeRecord> edges, string sysName, string targetType, string member, string action, SyntaxNode node, string repoRoot)
    {
        var lineSpan = node.GetLocation().GetLineSpan();
        string relPath = Path.GetRelativePath(repoRoot, lineSpan.Path);
        int line = lineSpan.StartLinePosition.Line + 1;
        string snippet = node.ToString().Trim();
        if (snippet.Length > 140) snippet = snippet[..140] + "...";

        edges.Add(new EdgeRecord(sysName, targetType, member, action, relPath, line, snippet));
    }
}
