using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.Tests.Core;

public sealed class EqualizerPresetsTests
{
    [Fact]
    public void Bass_BoostsLowBandsAndLowersPreamp()
    {
        EqualizerPreset bass = EqualizerPresets.Get("Bass");
        Assert.Equal(6f, bass.Gains[0]);
        Assert.Equal(0f, bass.Gains[9]);
        Assert.Equal(-3f, bass.PreampDb);
    }

    [Theory]
    [InlineData("Plano")]
    [InlineData("no existe")]
    public void UnknownName_IsFlat(string name)
    {
        EqualizerPreset flat = EqualizerPresets.Get(name);
        for (int i = 0; i < EqualizerGains.BandCount; i++)
        {
            Assert.Equal(0f, flat.Gains[i]);
        }

        Assert.Equal(0f, flat.PreampDb);
    }
}
