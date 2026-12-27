using System.Buffers.Binary;
using System.Text;
using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class ShaderDiskCacheTests
{
    [Fact]
    public void AStoredShaderIsReadByTheNextStartUnlessItsFileIsDamaged()
    {
        string directory = Path.Combine(Path.GetTempPath(), "progpu-shader-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] key = D3DCompileCache.CreateKey("1"u8, "source"u8, "main"u8, "ps_5_1"u8, 2, 0);
            byte[] other = D3DCompileCache.CreateKey("2"u8, "source"u8, "main"u8, "ps_5_1"u8, 2, 0);
            byte[] value = [1, 2, 3, 4];
            Assert.Null(new ShaderDiskCache(directory).TryLoad(key));
            new ShaderDiskCache(directory).Store(key, value);

            var next = new ShaderDiskCache(directory);
            Assert.Equal(value, next.TryLoad(key));
            Assert.Null(next.TryLoad(other));

            string file = Assert.Single(Directory.GetFiles(directory));
            File.Copy(file, Path.Combine(directory, Convert.ToHexStringLower(other) + ".shader"));
            Assert.Null(next.TryLoad(other));

            byte[] content = File.ReadAllBytes(file);
            content[^1] ^= 1;
            File.WriteAllBytes(file, content);
            Assert.Null(next.TryLoad(key));
            next.Store(key, value);
            Assert.Equal(value, next.TryLoad(key));

            // Over the limit the first store of a process makes room, and leaves files of others alone.
            string foreign = Path.Combine(directory, "notes.txt");
            File.WriteAllText(foreign, "x");
            new ShaderDiskCache(directory, sizeLimit: 1).Store(other, value);
            Assert.Null(next.TryLoad(key));
            Assert.Equal(value, next.TryLoad(other));
            Assert.True(File.Exists(foreign));

            // A folder that cannot be made: no cache, no exception.
            var impossible = new ShaderDiskCache(Path.Combine(foreign, "below"));
            impossible.Store(key, value);
            Assert.Null(impossible.TryLoad(key));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheSettingTurnsTheCacheOffOrMovesIt()
    {
        string folder = Path.GetTempPath();
        Assert.NotNull(ShaderDiskCache.Create(null, folder));
        Assert.Null(ShaderDiskCache.Create("off", folder));
        Assert.Null(ShaderDiskCache.Create(null, ""));
        Assert.NotNull(ShaderDiskCache.Create(folder, ""));
    }

    [Fact]
    public unsafe void TheImportOfTheCompilerIsFoundInALoadedModule()
    {
        // The smallest loaded 64-bit module with one imported library and two functions, the first by number.
        byte[] image = new byte[0x400];
        void Write32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(offset), value);
        void Write64(int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(offset), value);
        void WriteName(int offset, string value) => Encoding.ASCII.GetBytes(value, image.AsSpan(offset));
        Write32(0, 0x5A4D);
        Write32(0x3C, 0x80);
        Write32(0x80, 0x4550);
        Write32(0x98, 0x20B);
        Write32(0x98 + 112 + 8, 0x200);
        Write32(0x200, 0x300);
        Write32(0x20C, 0x280);
        Write32(0x210, 0x340);
        WriteName(0x280, "D3DCOMPILER_47.dll");
        Write64(0x300, (1ul << 63) | 7);
        Write64(0x308, 0x2A0);
        WriteName(0x2A2, "D3DCompile");

        fixed (byte* module = image)
        {
            Assert.Equal((nint)(module + 0x348), (nint)D3DCompileCache.FindImport(module, "d3dcompiler_47.dll", "D3DCompile"));
            Assert.Equal(0, (nint)D3DCompileCache.FindImport(module, "d3dcompiler_47.dll", "D3DCompile2"));
            Assert.Equal(0, (nint)D3DCompileCache.FindImport(module, "d3d12.dll", "D3DCompile"));
        }
    }
}
