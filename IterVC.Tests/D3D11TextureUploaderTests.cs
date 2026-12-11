using IterVC.SteamVR;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class D3D11TextureUploaderTests
{
    [DataTestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(99)] // No such adapter: falls back to the default one.
    public void Upload_CreatesATextureAndFollowsSizeChanges(int adapterIndex)
    {
        using var uploader = D3D11TextureUploader.TryCreate(adapterIndex);
        if (uploader is null) Assert.Inconclusive("Direct3D 11 hardware is not available on this machine.");

        var small = uploader.Upload(new byte[4 * 2 * 4], 4, 2);
        Assert.AreNotEqual(IntPtr.Zero, small);
        Assert.AreEqual(small, uploader.Upload(new byte[4 * 2 * 4], 4, 2), "Same size reuses the texture.");
        Assert.AreNotEqual(IntPtr.Zero, uploader.Upload(new byte[8 * 3 * 4], 8, 3));
    }
}
