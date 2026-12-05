using Avalonia.Threading;
using Sloperator.App.ViewModels;
using Sloperator.Core.Media;
using Xunit;

namespace Sloperator.App.Tests;

/// <summary>Picture files in the File inspector, including one Windows has no decoder for.</summary>
public sealed class PictureInspectorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bb-picture-panel-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

#if WINDOWS
    [Fact]
    public void An_unsupported_dds_says_it_cannot_be_read_instead_of_a_null_reference()
    {
        PictureFile.Os ??= Sloperator.Platform.Windows.WindowsPictures.Decode;
        var path = Path.Combine(_dir, "uncompressed.dds");
        File.WriteAllBytes(path, UncompressedDds());
        HeadlessApp.Run(() =>
        {
            using var vm = new FileInspectorViewModel(new PreviewServices(null, () => null));
            vm.Show(path);
            for (var i = 0; i < 200 && vm.Message?.StartsWith("Can't be shown:") != true; i++)
            {
                Thread.Sleep(10);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal("Can't be shown: Nothing on this PC can read this picture.", vm.Message);
            Assert.Null(vm.Picture);
            return 0;
        });
    }

    /// <summary>A valid 4x4, uncompressed, 24-bit DDS. Windows' DDS decoder reads compressed textures, not this variant.</summary>
    private static byte[] UncompressedDds()
    {
        using var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write("DDS "u8);
        w.Write(124); w.Write(0x100f); w.Write(4); w.Write(4); w.Write(12); w.Write(0); w.Write(0);
        for (var i = 0; i < 11; i++) w.Write(0);
        w.Write(32); w.Write(0x40); w.Write(0); w.Write(24);
        w.Write(0x00ff0000); w.Write(0x0000ff00); w.Write(0x000000ff); w.Write(0);
        w.Write(0x1000); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (var i = 0; i < 16; i++)
        {
            w.Write((byte)60); w.Write((byte)60); w.Write((byte)200);
        }
        w.Flush();
        return file.ToArray();
    }
#endif
}
