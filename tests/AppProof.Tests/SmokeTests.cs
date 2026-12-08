using Xunit;

namespace AppProof.Tests;

public class SmokeTests
{
    [Fact]
    public void SolutionBuildsAndTestRunnerWorks()
    {
        Assert.Equal("AppProof", typeof(AppProof.App).Assembly.GetName().Name);
    }
}
