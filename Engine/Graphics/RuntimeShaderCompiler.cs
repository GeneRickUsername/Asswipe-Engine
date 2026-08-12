using Silk.NET.Shaderc;

namespace Asswipe.Engine.Graphics;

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
    }

    /// <summary>
    /// Compiles GLSL code string into SPIR-V bytecode.
    /// </summary>
    /// <param name="source">GLSL code text</param>
    /// <param name="fileName">Name for error logging (e.g., "shader.vert")</param>
    /// <param name="stage">Shader stage (Vertex, Fragment, Compute, etc.)</param>
    public unsafe byte[] CompileGlslToSpirv(string source, string fileName, ShaderKind stage)
    {
        CompilationResult* result = _shaderc.CompileIntoSpv(
            _compiler,
            source,
            (nuint)source.Length,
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

    public unsafe void Dispose()
    {
        if (_options != null) _shaderc.CompileOptionsRelease(_options);
        if (_compiler != null) _shaderc.CompilerRelease(_compiler);
        _shaderc.Dispose();
    }
}