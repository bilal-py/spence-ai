using SpenceAI.Application.Settings;

namespace SpenceAI.Tests;

public class LocalModelsTests
{
    [Theory]
    [InlineData(0, "gemma3:4b")]
    [InlineData(4, "gemma3:4b")]
    [InlineData(8, "gemma3:4b")]
    [InlineData(16, "gemma3:4b")]
    [InlineData(24, "gemma3:12b")]
    [InlineData(64, "gemma3:12b")]
    public void Recommends_the_biggest_model_that_fits(int ramGb, string expected) =>
        Assert.Equal(expected, LocalModels.Recommend(ramGb).Name);

    [Theory]
    [InlineData("gemma3:4b", true)]
    [InlineData("llama3.2", true)]
    [InlineData("library/qwen3-vl:8b", true)]
    [InlineData("hf.co/user/model:Q4_K_M", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("-rf", false)]
    [InlineData("gemma3:4b; rm -rf /", false)]
    [InlineData("a b", false)]
    public void Accepts_only_model_names(string? name, bool valid) =>
        Assert.Equal(valid, LocalModels.IsValidName(name));
}
