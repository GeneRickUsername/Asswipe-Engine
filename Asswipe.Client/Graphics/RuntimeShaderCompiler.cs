using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Silk.NET.Shaderc;

namespace Asswipe.Client.Graphics;

public class RuntimeShaderCompiler : IDisposable
{
    private Shaderc? _shaderc;
    private unsafe Compiler* _compiler;
    private unsafe CompileOptions* _options;

    private static readonly string CacheDirectory = ResolveCacheDirectory();

    private static string ResolveCacheDirectory()
    {
        string? env = Environment.GetEnvironmentVariable("ASSWIPE_SHADER_CACHE");
        string dir = !string.IsNullOrWhiteSpace(env)
            ? env
            : Path.Combine(Path.GetTempPath(), "asswipe-shader-cache");
        try { Directory.CreateDirectory(dir); } catch { /* best-effort */ }
        return dir;
    }

    private unsafe void EnsureCompiler()
    {
        if (_compiler != null) return;
        _shaderc = Shaderc.GetApi();
        _compiler = _shaderc.CompilerInitialize();
        _options = _shaderc.CompileOptionsInitialize();

        // Set optimization level and target Vulkan environment
        _shaderc.CompileOptionsSetOptimizationLevel(_options, OptimizationLevel.Performance);
        _shaderc.CompileOptionsSetTargetEnv(_options, TargetEnv.Vulkan, (uint)EnvVersion.Vulkan13);
        _shaderc.CompileOptionsSetTargetSpirv(_options, SpirvVersion.Shaderc15);
    }

    private static string CachePath(string source, ShaderKind stage, bool isHlsl)
    {
        string key = $"v1|vk13|spv15|perf|{(int)stage}|{(isHlsl ? 1 : 0)}|{source}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Path.Combine(CacheDirectory, Convert.ToHexString(hash) + ".spv");
    }

    /// <summary>
    /// Compiles GLSL code string into SPIR-V bytecode (with content-addressed disk cache).
    /// </summary>
    /// <param name="source">GLSL code text</param>
    /// <param name="fileName">Name for error logging (e.g., "shader.vert")</param>
    /// <param name="stage">Shader stage (Vertex, Fragment, Compute, etc.)</param>
    public unsafe byte[] CompileGlslToSpirv(string source, string fileName, ShaderKind stage, bool isHlsl = false)
    {
        string cacheFile = CachePath(source, stage, isHlsl);
        try
        {
            if (File.Exists(cacheFile))
            {
                byte[] cached = File.ReadAllBytes(cacheFile);
                if (cached.Length >= 4 && (cached.Length & 3) == 0)
                    return cached;
            }
        }
        catch { /* cache read miss/race — fall through to compile */ }

        EnsureCompiler();

        if (isHlsl)
            _shaderc!.CompileOptionsSetSourceLanguage(_options, SourceLanguage.Hlsl);
        else
            _shaderc!.CompileOptionsSetSourceLanguage(_options, SourceLanguage.Glsl);

        CompilationResult* result = _shaderc.CompileIntoSpv(
            _compiler,
            source,
            (nuint)Encoding.UTF8.GetByteCount(source),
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

        // Atomic best-effort write to shared disk cache so concurrent test processes stay race-free.
        try
        {
            string tmp = $"{cacheFile}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp";
            File.WriteAllBytes(tmp, spirvBytes);
            File.Move(tmp, cacheFile, overwrite: true);
        }
        catch { /* ignore cache write contention */ }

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
    public byte[] LoadShaderFromFile(string filePath, ShaderKind stage, bool isHlsl = false)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Shader file not found at: {filePath}");

        string sourceCode = WithIncludes(filePath);
        string fileName = Path.GetFileName(filePath);

        return CompileGlslToSpirv(sourceCode, fileName, stage, isHlsl);
    }

    public unsafe void Dispose()
    {
        if (_shaderc != null)
        {
            if (_options != null) { _shaderc.CompileOptionsRelease(_options); _options = null; }
            if (_compiler != null) { _shaderc.CompilerRelease(_compiler); _compiler = null; }
            _shaderc.Dispose();
            _shaderc = null;
        }
    }
}
