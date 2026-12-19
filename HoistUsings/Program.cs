using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

if (args.Length == 0 || !Directory.Exists(args[0]))
{
    Console.WriteLine("Usage: dotnet run -- <path-to-repo>");
    return;
}

var csFiles = Directory.EnumerateFiles(args[0], "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

foreach (var file in csFiles)
{
    var code = File.ReadAllText(file);
    var tree = CSharpSyntaxTree.ParseText(code);
    var root = tree.GetCompilationUnitRoot();

    var rewriter = new NamespaceHoister("Asswipe.");
    var newRoot = (CompilationUnitSyntax)rewriter.Visit(root);

    if (rewriter.ExtractedNamespaces.Count > 0)
    {
        var existingUsings = newRoot.Usings.Select(u => u.Name?.ToString()).ToHashSet();
        var newUsings = rewriter.ExtractedNamespaces
            .Where(ns => !existingUsings.Contains(ns))
            .Select(ns => SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(ns)).NormalizeWhitespace()
                .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed));

        newRoot = newRoot.AddUsings(newUsings.ToArray());
        File.WriteAllText(file, newRoot.ToFullString());
        Console.WriteLine($"Updated: {Path.GetFileName(file)} (+{rewriter.ExtractedNamespaces.Count} using(s))");
    }
}

class NamespaceHoister(string prefix) : CSharpSyntaxRewriter
{
    public HashSet<string> ExtractedNamespaces { get; } = [];

    public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
    {
        // Only process the outermost QualifiedName so we don't split mid-namespace
        if (node.Parent is QualifiedNameSyntax)
            return base.VisitQualifiedName(node);

        // Skip namespace declarations and existing using directives
        if (node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>()?.Name == node ||
            node.FirstAncestorOrSelf<UsingDirectiveSyntax>() != null)
            return base.VisitQualifiedName(node);

        var leftText = node.Left.ToString();
        if (leftText.StartsWith(prefix, StringComparison.Ordinal))
        {
            // Keep nested types intact if the right side is still PascalCase-heavy, 
            // or hoist if the namespace segments are standard namespaces.
            ExtractedNamespaces.Add(leftText);

            // Visit the right side in case it's a generic name like List<Asswipe.Client.Foo>
            var simplifiedRight = (SimpleNameSyntax)Visit(node.Right)!;
            return simplifiedRight.WithTriviaFrom(node);
        }

        return base.VisitQualifiedName(node);
    }
}
