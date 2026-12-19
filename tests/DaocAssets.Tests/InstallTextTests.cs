// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using DaocAssets;
using Xunit;

namespace DaocAssets.Tests;

public class InstallTextTests
{
    [Fact]
    public void WindowsDashIsAnEnDash()
    {
        // styles.csv row 441 as the install has it: 0x96 between the words.
        byte[] row = [.. Encoding.ASCII.GetBytes("Paladin Thrust "), 0x96, .. Encoding.ASCII.GetBytes("ratfang")];
        Assert.Equal("Paladin Thrust –ratfang", InstallFiles.DecodeText(row));
    }

    [Fact]
    public void Utf8StaysUtf8()
    {
        Assert.Equal("Paladin Thrust –ratfang", InstallFiles.DecodeText(Encoding.UTF8.GetBytes("Paladin Thrust –ratfang")));
        Assert.Equal("ab", InstallFiles.DecodeText([0xEF, 0xBB, 0xBF, (byte)'a', (byte)'b']));   // a byte-order mark is dropped
        Assert.Equal("", InstallFiles.DecodeText([]));
    }
}
