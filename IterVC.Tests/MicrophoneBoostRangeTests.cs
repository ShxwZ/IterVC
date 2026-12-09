using IterVC.Core.Interfaces;
using IterVC.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace IterVC.Tests;

[TestClass]
public sealed class MicrophoneBoostRangeTests
{
    [TestMethod]
    public void BoostSlider_ReachesEightTimesAtTheRightEndAndHalfAtTheLeftEnd()
    {
        var viewModel = new MicrophoneViewModel(Mock.Of<IAudioRouterService>(), Mock.Of<IMicrophoneService>(),
            Mock.Of<IDeviceService>(), Mock.Of<ISettingsService>(), NullLogger<MicrophoneViewModel>.Instance);

        viewModel.BoostDb = MicrophoneViewModel.BoostMaximumDb;
        Assert.AreEqual(8f, viewModel.Boost, 1e-4f);

        viewModel.BoostDb = MicrophoneViewModel.BoostMinimumDb;
        Assert.AreEqual(0.5f, viewModel.Boost, 1e-4f);

        viewModel.BoostDb = 12f;
        Assert.AreEqual(3.98f, viewModel.Boost, 0.01f, "Intermediate positions follow the dB scale.");
    }
}
