using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

public class PatientTests
{
    [Fact]
    public void A_file_that_is_busy_for_a_moment_opens_after_all()
    {
        int tries = 0;
        Assert.Equal("open", Patient.Open(() => ++tries < 4 ? throw new UnauthorizedAccessException() : "open"));
        Assert.Equal(4, tries);
    }

    [Fact]
    public void Real_problems_are_reported_at_once_and_endless_ones_in_the_end()
    {
        int tries = 0;
        Assert.Throws<FileNotFoundException>(() => Patient.Open<int>(() => { tries++; throw new FileNotFoundException(); }));
        Assert.Equal(1, tries);
        Assert.Throws<UnauthorizedAccessException>(() => Patient.Open<int>(() => throw new UnauthorizedAccessException()));
    }
}
