using ClinicApi.Domain;

namespace ClinicApi.Tests;

public class ClinicIdTests
{
    [Fact]
    public void New_ReturnsVersion7()
    {
        var id = ClinicId.New();

        // The version nibble is the first character of the third group.
        Assert.Equal('7', id.ToString()[14]);
    }

    [Fact]
    public void New_ReturnsDistinctValues()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => ClinicId.New()).ToArray();

        Assert.Equal(ids.Length, ids.Distinct().Count());
    }
}
