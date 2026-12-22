using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using RechnungsWerk.Core.Formatting;

namespace RechnungsWerk.Web.Components.Shared;

/// <summary>
/// Zahlenfeld in deutscher Schreibweise wie <see cref="DecimalInput"/> – nur darf es leer bleiben, etwa der Betrag eines
/// Belegs, den noch niemand eingetragen hat.
/// </summary>
public sealed class OptionalDecimalInput : InputBase<decimal?>
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "input");
        builder.AddMultipleAttributes(1, AdditionalAttributes);
        builder.AddAttribute(2, "type", "text");
        builder.AddAttribute(3, "inputmode", "decimal");
        builder.AddAttribute(4, "autocomplete", "off");
        if (!string.IsNullOrEmpty(NameAttributeValue))
        {
            builder.AddAttribute(5, "name", NameAttributeValue);
        }

        if (!string.IsNullOrEmpty(CssClass))
        {
            builder.AddAttribute(6, "class", CssClass);
        }

        builder.AddAttribute(7, "value", CurrentValueAsString);
        builder.AddAttribute(8, "onchange", EventCallback.Factory.CreateBinder<string?>(this, value => CurrentValueAsString = value, CurrentValueAsString));
        builder.SetUpdatesAttributeName("value");
        builder.CloseElement();
    }

    protected override string FormatValueAsString(decimal? value) => value?.ToString("#,##0.00##########", GermanFormat.Culture) ?? "";

    protected override bool TryParseValueFromString(string? value, out decimal? result, [NotNullWhen(false)] out string? validationErrorMessage)
    {
        validationErrorMessage = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            result = null;
            return true;
        }

        if (GermanFormat.TryParseDecimal(value, out var parsed))
        {
            result = parsed;
            return true;
        }

        result = null;
        validationErrorMessage = DisplayName is null
            ? "Bitte gib die Zahl mit Komma ein, z. B. 1.234,50."
            : $"{DisplayName}: Bitte gib die Zahl mit Komma ein, z. B. 1.234,50.";
        return false;
    }
}
