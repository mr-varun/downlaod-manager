using System.Text.Json;

namespace Vdm.Core.Tests;

public class PhoneInputTests
{
    private static PhoneInput? Read(string json) => PhoneInput.Read(JsonDocument.Parse(json).RootElement);

    [Theory]
    [InlineData("""{"t":"move","x":1}""")]
    [InlineData("""{"t":"move","x":"1","y":2}""")]
    [InlineData("""{"t":"move","x":1e999,"y":2}""")]
    [InlineData("""{"t":"button","b":"left"}""")]
    [InlineData("""{"t":"button","b":"fourth","down":true}""")]
    [InlineData("""{"t":"key","k":"nope"}""")]
    [InlineData("""{"t":"key","k":"a","mods":["a"]}""")]
    [InlineData("""{"t":"key","k":"a","mods":"ctrl"}""")]
    [InlineData("""{"t":"text","s":""}""")]
    [InlineData("""{"t":"hold","k":"a","down":true}""")]
    [InlineData("""{"t":"hold","k":"ctrl"}""")]
    [InlineData("""{"t":"other"}""")]
    [InlineData("[]")]
    public void WrongMessagesAreRefused(string json) => Assert.Null(Read(json));

    [Fact]
    public void VeryLongTextIsRefused() =>
        Assert.Null(Read(JsonSerializer.Serialize(new { t = "text", s = new string('a', PhoneInput.MaxText + 1) })));

    [Fact]
    public void HugeNumbersAreLimited()
    {
        Assert.Equal(4000, Read("""{"t":"move","x":1e9,"y":0}""")!.X);
        Assert.Equal(PhoneInput.MaxTimes, Read("""{"t":"key","k":"back","n":100000}""")!.Times);
        Assert.Equal(1, Read("""{"t":"key","k":"back","n":-3}""")!.Times);
    }

    [Theory]
    [InlineData("""{"t":"key","k":"c","mods":["ctrl"]}""", new ushort[] { 0x11, 0x43 })]
    [InlineData("""{"t":"key","k":"esc","mods":["ctrl","shift","ctrl"]}""", new ushort[] { 0x11, 0x10, 0x1B })]
    [InlineData("""{"t":"key","k":"win","mods":["win"]}""", new ushort[] { 0x5B })]
    [InlineData("""{"t":"key","k":"f12"}""", new ushort[] { 0x7B })]
    [InlineData("""{"t":"key","k":"9"}""", new ushort[] { 0x39 })]
    public void KeysComeOutHeldKeysFirst(string json, ushort[] codes) => Assert.Equal(codes, Read(json)!.Keys);

    [Theory]
    [InlineData("Ctrl + Shift+P", new ushort[] { 0x11, 0x10, 0x50 })]
    [InlineData("windows+Escape", new ushort[] { 0x5B, 0x1B })]
    [InlineData("F5", new ushort[] { 0x74 })]
    [InlineData("ctrl+plus", new ushort[] { 0x11, 0xBB })]
    [InlineData("win", new ushort[] { 0x5B })]
    [InlineData("a+b", null)]
    [InlineData("ctrl+", null)]
    [InlineData("ctrl+ctrl", null)]
    [InlineData("", null)]
    [InlineData("hello", null)]
    public void TypedCombinationsAreRead(string text, ushort[]? codes) => Assert.Equal(codes, PhoneKeys.Parse(text));

    [Fact]
    public void NewKindsOfKeysAreSavedAndCleaned()
    {
        var dir = Directory.CreateTempSubdirectory("vdm-kinds-").FullName;
        try
        {
            var path = Path.Combine(dir, "devpad.json");
            new PadLayout(path).Update(p => p[0].Keys.AddRange(new[]
            {
                new PadKey { Name = "Palette", Kind = PadKinds.Keys, Target = "ctrl+shift+p", Emoji = "🎨", Color = "pink" },
                new PadKey { Name = "Run", Kind = PadKinds.Command, Target = "npm run dev", Folder = @" D:\site ", Color = "nonsense", Emoji = "far too long" },
                new PadKey { Name = "Lock", Kind = PadKinds.Action, Target = "lock" },
                new PadKey { Name = "Bad", Kind = PadKinds.Action, Target = "format" },
                new PadKey { Name = "Bad", Kind = PadKinds.Keys, Target = "a+b" },
                new PadKey { Name = "Bad", Kind = PadKinds.Text, Target = new string('x', PadKinds.MaxText + 1) },
            }));
            var keys = new PadLayout(path).Pages[0].Keys;
            Assert.Equal(new[] { "Palette", "Run", "Lock" }, keys.Select(k => k.Name));
            Assert.Equal(("🎨", "pink"), (keys[0].Emoji, keys[0].Color));
            Assert.Equal((@"D:\site", "", "f"), (keys[1].Folder, keys[1].Color, keys[1].Emoji));
            Assert.Equal("🔒", PadLooks.Emoji(keys[2]));
            Assert.All(PcActions.All, a => Assert.True(PadKinds.IsValid(PadKinds.Action, a.Id)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void EveryKeyOnThePhonePageIsKnown()
    {
        // The page is a file of its own: a name spelled differently there would end the connection.
        using var file = new StreamReader(typeof(PhoneServer).Assembly.GetManifestResourceStream("phone/input.js")!);
        var js = file.ReadToEnd();
        var names = System.Text.RegularExpressions.Regex.Matches(js, "k: \"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.True(names.Count > 40, $"only {names.Count} keys found");
        Assert.All(names, n => Assert.True(PhoneKeys.Code(n) != null, n));
    }

    [Fact]
    public void ALateBurstIsSpreadOutAndNothingIsLost()
    {
        var s = new Smoother(0.6);
        s.Add(100, -100);
        int x = 0, y = 0, steps = 0, biggest = 0;
        while (s.HasSteps) { var (a, b) = s.Take(); x += a; y += b; steps++; biggest = Math.Max(biggest, Math.Abs(a)); Assert.True(steps < 20); }
        Assert.Equal((100, -100), (x, y));
        Assert.InRange(steps, 3, 10);
        Assert.Equal(60, biggest);
    }

    [Fact]
    public void SlowMovementsAddUp()
    {
        var s = new Smoother(0.6);
        int x = 0;
        for (int i = 0; i < 40; i++) { s.Add(0.25, 0); x += s.Take().X; }
        Assert.Equal(10, x);
        s.Add(0.9, 0);
        Assert.False(s.HasSteps);
        s.Add(7, 0);
        Assert.Equal(7, s.Take(all: true).X);
    }

    [Fact]
    public void AGKeyOpensOnlyOneApp()
    {
        var dir = Directory.CreateTempSubdirectory("vdm-gkey-").FullName;
        try
        {
            var path = Path.Combine(dir, "devpad.json");
            var pad = new PadLayout(path);
            pad.Update(p => p[0].Keys.AddRange(new[]
            {
                new PadKey { Name = "One", Kind = PadKinds.Web, Target = "https://example.com", GKey = 2 },
                new PadKey { Name = "Two", Kind = PadKinds.Web, Target = "https://example.org", GKey = 2 },
                new PadKey { Name = "Three", Kind = PadKinds.Web, Target = "https://example.net", GKey = 9 },
            }));
            Assert.Equal(new[] { 2, 0, 0 }, new PadLayout(path).Pages[0].Keys.Select(k => k.GKey));
        }
        finally { Directory.Delete(dir, true); }
    }
}
