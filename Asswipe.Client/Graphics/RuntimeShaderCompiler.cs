using System.Text.RegularExpressions;
using Silk.NET.Shaderc;

namespace Asswipe.Client.Graphics;

public class RuntimeShaderCompiler : IDisposable
{
    private readonly Shaderc _shaderc;
    private readonly unsafe Compiler* _compiler;
    private readonly unsafe CompileOptions* _options;

    public unsafe RuntimeShaderCompiler()
    {
        _shaderc = Shaderc.GetApi();
        _compiler = _shaderc.CompilerInitialize();
        _options = _shaderc.CompileOptionsInitialize();

        // Optional: Set optimization level and target Vulkan environment
        _shaderc.CompileOptionsSetOptimizationLevel(_options, OptimizationLevel.Performance);
        _shaderc.CompileOptionsSetTargetEnv(_options, TargetEnv.Vulkan, (uint)EnvVersion.Vulkan13);
        _shaderc.CompileOptionsSetTargetSpirv(_options, SpirvVersion.Shaderc15);
    }

    /// <summary>
    /// Compiles GLSL code string into SPIR-V bytecode.
    /// </summary>
    /// <param name="source">GLSL code text</param>
    /// <param name="fileName">Name for error logging (e.g., "shader.vert")</param>
    /// <param name="stage">Shader stage (Vertex, Fragment, Compute, etc.)</param>
    public unsafe byte[] CompileGlslToSpirv(string source, string fileName, ShaderKind stage, bool isHlsl = false)
    {
        if (isHlsl)
            _shaderc.CompileOptionsSetSourceLanguage(_options, SourceLanguage.Hlsl);
        else
            _shaderc.CompileOptionsSetSourceLanguage(_options, SourceLanguage.Glsl);

        CompilationResult* result = _shaderc.CompileIntoSpv(
            _compiler,
            source,
            (nuint)System.Text.Encoding.UTF8.GetByteCount(source),
            stage,
            fileName,
            "main",
            _options
        );

        CompilationStatus status = _shaderc.ResultGetCompilationStatus(result);

        if (status != CompilationStatus.Success)
        {
            string errorMessage = _shaderc.ResultGetErrorMessageS(result);
            _shaderc.ResultRelease(result);
            throw new Exception($"[Shader Compiler Error] ({fileName}):\n{errorMessage}");
        }

        nuint length = _shaderc.ResultGetLength(result);
        byte* bytesPtr = _shaderc.ResultGetBytes(result);

        byte[] spirvBytes = new byte[length];
        fixed (byte* destPtr = spirvBytes)
        {
            Buffer.MemoryCopy(bytesPtr, destPtr, length, length);
        }

        _shaderc.ResultRelease(result);
        return spirvBytes;
    }

    /// <summary>The file's text with every <c>#include "other.glsl"</c> line replaced by that file, found next to it.</summary>
    public static string WithIncludes(string filePath)
    {
        string folder = Path.GetDirectoryName(filePath) ?? string.Empty;
        return Include.Replace(File.ReadAllText(filePath), m => WithIncludes(Path.Combine(folder, m.Groups[1].Value)));
    }

    private static readonly Regex Include = new("""^[ \t]*#include[ \t]+"([^"]+)"[ \t]*\r?$""", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>
    /// Loads and compiles a GLSL or HLSL shader file into SPIR-V byte code.
    /// </summary>
    public unsafe byte[] LoadShaderFromFile(string filePath, ShaderKind stage, bool isHlsl = false)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Shader file not found at: {filePath}");

        string sourceCode = WithIncludes(filePath);
        string fileName = Path.GetFileName(filePath);

        CompileOptions* options = _shaderc.CompileOptionsInitialize();

        return CompileGlslToSpirv(sourceCode, fileName, stage, isHlsl);
    }

    public unsafe void Dispose()
    {
        if (_options != null) _shaderc.CompileOptionsRelease(_options);
        if (_compiler != null) _shaderc.CompilerRelease(_compiler);
        _shaderc.Dispose();
    }
}
