namespace ProxyDelete.Tests;

public class PathMatchTests
{
    [Theory]
    [InlineData(@"C:\a\b.txt", @"C:\a", true)]
    [InlineData(@"c:\A\B.TXT", @"C:\a\", true)]
    [InlineData(@"C:\a", @"C:\a", true)]
    [InlineData(@"C:\ab\c.txt", @"C:\a", false)]
    [InlineData(@"\\?\C:\a\b.txt", @"C:\a", true)]
    [InlineData(@"\\?\UNC\srv\share\x", @"\\srv\share", true)]
    [InlineData(@"C:\測試 資料夾\報告.txt", @"C:\測試 資料夾", true)]
    public void IsSameOrUnder_Matches(string candidate, string target, bool expected)
        => Assert.Equal(expected, PathMatch.IsSameOrUnder(candidate, target));

    [Fact]
    public void Normalize_KeepsDriveRoot() => Assert.Equal(@"C:\", PathMatch.Normalize(@"C:\"));
}
