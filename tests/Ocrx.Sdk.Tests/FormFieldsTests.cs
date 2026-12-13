using Ocrx.Sdk.Forms;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// <see cref="FormFields.Validate"/>: the checks that keep a form the page cannot draw from ever being
/// sent, moved here from the WinForms form of the former <c>Ocrx.Sdk.Window</c> package.
/// </summary>
public class FormFieldsTests
{
    public static TheoryData<string, FormField[]> Undrawable => new()
    {
        { "Duplicate field id a.", [new ToggleField("a", "A", true), new StringField("a", "A", "")] },
        { "Duplicate field id a.", [new GroupField("g", "G", [new ToggleField("a", "A", true)]), new IntField("a", "A", 1)] },
        { "Group inner: groups do not nest.", [new GroupField("outer", "O", [new GroupField("inner", "I", [])])] },
        { "A field id is empty.", [new ToggleField("", "A", true)] },
        { "Field n: Step must be above 0.", [new IntField("n", "N", 1, Step: 0)] },
        { "Field n: Max must be above Min.", [new IntField("n", "N", 1, Min: 5, Max: 5)] },
        { "Field n: Max - Min must be a whole number of Steps.", [new FloatField("n", "N", 0, Min: 0, Max: 1, Step: 0.3)] },
        { "Field n: Value, Min and Max must be finite numbers.", [new FloatField("n", "N", double.NaN)] },
        { "Field n: Value, Min and Max must be finite numbers.", [new FloatField("n", "N", 0, Max: double.PositiveInfinity)] },
        { "Field n: Step must be at least 1E-06.", [new FloatField("n", "N", 0, Step: 1e-7)] },
        { "Field s: Options is null or holds a null.", [new SelectField("s", "S", "a", null!)] },
        { "Field s: Options is null or holds a null.", [new SelectField("s", "S", "a", [null!])] },
        { "Group g: Fields is null.", [new GroupField("g", "G", null!)] },
        { "A form field is null.", [null!] },
    };

    [Theory]
    [MemberData(nameof(Undrawable))]
    public void Validate_RefusesAFormThePageCannotDraw(string message, FormField[] fields)
    {
        var ex = Assert.Throws<ArgumentException>(() => FormFields.Validate(fields));

        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public void Validate_AcceptsEveryKind_AndHelpFieldsMayShareIds()
    {
        FormFields.Validate(
        [
            new SelectField("s", "S", "a", [new SelectOption("a", "A")]),
            new ToggleField("t", "T", false),
            new IntField("i", "I", 3, Min: 0, Max: 10),
            new FloatField("f", "F", 0.5, Min: 0, Max: 1, Step: 0.1),
            new StringField("x", "X", ""),
            new GroupField("g", "G", [new HelpField("h", "Text"), new HelpField("h", "More")]),
        ]);
    }

    [Fact]
    public void FindEditable_LooksInsideGroups_AndNeverReturnsGroupsOrHelp()
    {
        var inner = new ToggleField("t", "T", true);
        FormField[] fields = [new HelpField("h", "Text"), new GroupField("g", "G", [inner])];

        Assert.Same(inner, FormFields.FindEditable(fields, "t"));
        Assert.Null(FormFields.FindEditable(fields, "g"));
        Assert.Null(FormFields.FindEditable(fields, "h"));
        Assert.Null(FormFields.FindEditable(fields, "missing"));
    }
}
