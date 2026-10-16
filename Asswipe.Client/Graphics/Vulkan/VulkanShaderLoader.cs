using System.Text;

using Buffer = System.Buffer;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe class VulkanShaderLoader : IDisposable
{
    private readonly Shaderc _shaderc;
    private readonly Compiler* _compiler;

    public VulkanShaderLoader()
    {
        _shaderc = Shaderc.GetApi();
        _compiler = _shaderc.CompilerInitialize();

        if (_compiler == null)
            throw new InvalidOperationException("[Shaderc] Failed to initialize native shader compiler.");
    }   

    /// <summary>
    /// Loads and compiles a GLSL or HLSL shader file into SPIR-V byte code.
    /// </summary>
    public byte[] LoadShaderFromFile(string filePath, ShaderKind stage, bool isHlsl = false)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Shader file not found at: {filePath}");

        string sourceCode = File.ReadAllText(filePath);
        string fileName = Path.GetFileName(filePath);

        CompileOptions* options = _shaderc.CompileOptionsInitialize();

        if (isHlsl)
            _shaderc.CompileOptionsSetSourceLanguage(options, SourceLanguage.Hlsl);
        else
            _shaderc.CompileOptionsSetSourceLanguage(options, SourceLanguage.Glsl);

        _shaderc.CompileOptionsSetOptimizationLevel(options, OptimizationLevel.Performance);

        CompilationResult* result;
        fixed (byte* pSource = Encoding.UTF8.GetBytes(sourceCode))
        fixed (byte* pFileName = Encoding.UTF8.GetBytes(fileName))
        fixed (byte* pEntryPoint = Encoding.UTF8.GetBytes("main"))
        {
            result = _shaderc.CompileIntoSpv(
                _compiler,
                pSource,
                (nuint)sourceCode.Length,
                stage,
                pFileName,
                pEntryPoint,
                options
            );
        }

        var status = _shaderc.ResultGetCompilationStatus(result);
        if (status != CompilationStatus.Success)
        {
            sbyte* pError = (sbyte*) _shaderc.ResultGetErrorMessage(result);
            string errorMsg = new string(pError);

            // Clean up handles before throwing
            _shaderc.ResultRelease(result);
            _shaderc.CompileOptionsRelease(options);

            throw new Exception($"[Shader Compiler Error] Failed to compile '{fileName}':\n{errorMsg}");
        }

        nuint length = _shaderc.ResultGetLength(result);
        byte* pBytes = _shaderc.ResultGetBytes(result);

        byte[] spirvBytes = new byte[length];
        fixed (byte* pDest = spirvBytes)
        {
            Buffer.MemoryCopy(pBytes, pDest, length, length);
        }

        // 5. Clean up per-compilation resources
        _shaderc.ResultRelease(result);
        _shaderc.CompileOptionsRelease(options);

        return spirvBytes;
    }

    public static unsafe ShaderModule LoadShaderModule(Vk vk, Device device, string filePath)
    {
        byte[] shaderBytes = File.ReadAllBytes(filePath);
        fixed (byte* ptr = shaderBytes)
        {
            ShaderModuleCreateInfo createInfo = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)shaderBytes.Length,
                PCode = (uint*)ptr
            };

            vk.CreateShaderModule(device, &createInfo, null, out ShaderModule shaderModule);
            return shaderModule;
        }
    }

    public void Dispose()
    {
        if (_compiler != null) _shaderc.CompilerRelease(_compiler);
        _shaderc.Dispose();
    }

}
