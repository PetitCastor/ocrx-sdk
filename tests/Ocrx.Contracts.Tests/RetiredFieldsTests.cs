using Google.Protobuf.Reflection;
using Ocrx.Contracts.Proto;
using Xunit;

namespace Ocrx.Contracts.Tests;

/// <summary>
/// The settings projection and the settings window were removed from the wire in 3.0. Their field
/// numbers and names stay reserved so they are never reused with another meaning, and a peer built
/// against 2.x that still sends them is read without error.
/// </summary>
public sealed class RetiredFieldsTests
{
    [Theory]
    [InlineData("Hello", new[] { 3 }, new[] { "has_settings_window" })]
    [InlineData("TrackRequest", new[] { 3 }, new[] { "settings" })]
    [InlineData("TrackResponse", new[] { 3, 5 }, new[] { "apply_settings", "open_settings" })]
    public void RetiredFields_AreReservedByNumberAndName(string message, int[] numbers, string[] names)
    {
        var descriptor = Message(message);

        foreach (var number in numbers)
            Assert.Contains(descriptor.ReservedRange, r => r.Start <= number && number < r.End);
        foreach (var name in names)
            Assert.Contains(name, descriptor.ReservedName);
    }

    [Theory]
    [InlineData("SettingsSpec")]
    [InlineData("SettingsField")]
    [InlineData("SettingsOption")]
    [InlineData("SettingsValue")]
    [InlineData("ApplySettings")]
    [InlineData("OpenSettings")]
    public void RetiredMessages_AreGone(string message)
        => Assert.DoesNotContain(File().MessageType, m => m.Name == message);

    [Fact]
    public void RetiredEnum_IsGone()
        => Assert.DoesNotContain(File().EnumType, e => e.Name == "SettingsFieldType");

    /// <summary>A Hello from a 2.x plugin that declared a settings window (field 3 = true).</summary>
    [Fact]
    public void AnOlderPluginsHello_StillParses_AndDeclaresNoPage()
    {
        byte[] bytes = [0x0A, 0x03, (byte)'o', (byte)'l', (byte)'d', 0x18, 0x01];

        var hello = Hello.Parser.ParseFrom(bytes);

        Assert.Equal("old", hello.ClientName);
        Assert.False(hello.HasPage);
    }

    /// <summary>A TrackRequest from a 2.x plugin publishing an empty SettingsSpec (field 3).</summary>
    [Fact]
    public void AnOlderPluginsSettingsSpec_ParsesAsNoArm()
    {
        byte[] bytes = [0x1A, 0x00];

        var request = TrackRequest.Parser.ParseFrom(bytes);

        Assert.Equal(TrackRequest.MsgOneofCase.None, request.MsgCase);
    }

    private static FileDescriptorProto File()
        => FileDescriptorProto.Parser.ParseFrom(CaptureReflection.Descriptor.SerializedData);

    private static DescriptorProto Message(string name)
        => File().MessageType.Single(m => m.Name == name);
}
