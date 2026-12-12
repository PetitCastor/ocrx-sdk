using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// The plugin side's copy of the page's state: what may cross the relay, how a message's type is
/// read, and what a page that opens later is sent.
/// </summary>
public class PageMessageStoreTests
{
    [Theory]
    [InlineData("""{"type":"data","rows":[]}""", "data")]
    [InlineData("""{"rows":[]}""", "")]
    [InlineData("""{"type":7}""", "")]
    [InlineData("""[{"type":"data"}]""", "")]
    [InlineData("42", "")]
    [InlineData("\"text\"", "")]
    [InlineData("null", "")]
    public void Validate_ReturnsTheTopLevelTypeOfAnObject_AndTheEmptyTypeOtherwise(string json, string type)
        => Assert.Equal(type, PageMessageStore.Validate(json));

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{} {}")]
    [InlineData("{'type':'data'}")]
    [InlineData("{\"a\":1,}")]
    public void Validate_RefusesAnythingButOneJsonText(string json)
        => Assert.Throws<ArgumentException>(() => PageMessageStore.Validate(json));

    [Fact]
    public void Validate_RefusesNull()
        => Assert.Throws<ArgumentNullException>(() => PageMessageStore.Validate(null!));

    [Fact]
    public void Validate_AcceptsAMessageExactlyAtTheCap_AndRefusesOneByteMore()
    {
        // A JSON string: two quotes plus the body, every character one UTF-8 byte.
        var atCap = "\"" + new string('a', PluginPage.MaxMessageBytes - 2) + "\"";
        var overCap = "\"" + new string('a', PluginPage.MaxMessageBytes - 1) + "\"";

        Assert.Equal("", PageMessageStore.Validate(atCap));
        Assert.Throws<ArgumentException>(() => PageMessageStore.Validate(overCap));
    }

    [Fact]
    public void Validate_CountsUtf8Bytes_NotCharacters()
    {
        // "é" is one char and two UTF-8 bytes: half the cap in characters is already the whole cap.
        var overCap = "\"" + new string('é', PluginPage.MaxMessageBytes / 2) + "\"";

        Assert.Throws<ArgumentException>(() => PageMessageStore.Validate(overCap));
    }

    [Fact]
    public void Retain_KeepsTheLatestOfEachType_InTheOrderTheyWereLastSent()
    {
        var store = new PageMessageStore();

        store.Retain("""{"type":"a","v":1}""");
        store.Retain("""{"type":"b","v":1}""");
        store.Retain("""{"type":"a","v":2}""");

        Assert.Equal(["""{"type":"b","v":1}""", """{"type":"a","v":2}"""], store.Snapshot());
    }

    [Fact]
    public void Retain_PutsEveryUntypedMessageInOneSlot()
    {
        var store = new PageMessageStore();

        store.Retain("1");
        store.Retain("""{"no":"type"}""");

        Assert.Equal(["""{"no":"type"}"""], store.Snapshot());
    }

    [Fact]
    public void Retain_RefusesOneTypeMoreThanTheLimit_ButStillReplacesKnownTypes()
    {
        var store = new PageMessageStore();
        for (var i = 0; i < PluginPage.MaxRetainedTypes; i++)
            store.Retain($$"""{"type":"t{{i}}"}""");

        var refused = Assert.Throws<InvalidOperationException>(() => store.Retain("""{"type":"one-more"}"""));
        Assert.Contains("SendToPageAsync", refused.Message);

        store.Retain("""{"type":"t0","v":2}""");
        Assert.Equal(PluginPage.MaxRetainedTypes, store.Snapshot().Count);
        Assert.Equal("""{"type":"t0","v":2}""", store.Snapshot()[^1]);
    }

    [Fact]
    public void Retain_WithAnExplicitType_KeepsTheMessageUnderIt_WhateverTheJsonSays()
    {
        var store = new PageMessageStore();

        store.Retain("""{"rows":[1]}""", "data");
        store.Retain("""{"rows":[2]}""", "data");
        store.Retain("""{"type":"settings"}""", "other");

        Assert.Equal(["""{"rows":[2]}""", """{"type":"settings"}"""], store.Snapshot());
    }

    [Fact]
    public void ExplicitAndSniffedTypes_NameTheSameSlots()
    {
        var store = new PageMessageStore();

        store.Retain("""{"type":"data","v":1}""");
        store.Retain("""{"v":2}""", "data");
        Assert.Equal(["""{"v":2}"""], store.Snapshot());

        store.Retain("""{"type":"data","v":3}""");
        Assert.Equal(["""{"type":"data","v":3}"""], store.Snapshot());
    }

    [Fact]
    public void TheExplicitEmptyType_IsTheSlotUntypedMessagesShare()
    {
        var store = new PageMessageStore();

        store.Retain("""{"no":"type"}""");
        store.Retain("[1]", "");

        Assert.Equal(["[1]"], store.Snapshot());
    }

    [Fact]
    public void ExplicitTypes_CountTowardsTheSameLimit()
    {
        var store = new PageMessageStore();
        for (var i = 0; i < PluginPage.MaxRetainedTypes - 1; i++)
            store.Retain("{}", $"t{i}");
        store.Retain("""{"type":"sniffed"}""");

        Assert.Throws<InvalidOperationException>(() => store.Retain("{}", "explicit-one-more"));
        Assert.Throws<InvalidOperationException>(() => store.Retain("""{"type":"sniffed-one-more"}"""));
    }

    [Fact]
    public void Retain_WithAnExplicitType_StillValidatesTheJson()
    {
        var store = new PageMessageStore();

        Assert.Throws<ArgumentException>(() => store.Retain("{", "data"));

        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public void Retain_OfAnInvalidMessage_KeepsNothing()
    {
        var store = new PageMessageStore();

        Assert.Throws<ArgumentException>(() => store.Retain("{"));

        Assert.Empty(store.Snapshot());
    }
}
