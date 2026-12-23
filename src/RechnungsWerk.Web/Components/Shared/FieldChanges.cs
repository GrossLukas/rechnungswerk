using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace RechnungsWerk.Web.Components.Shared;

/// <summary>
/// Meldet jedes geänderte Feld eines Formulars. Damit nimmt eine Seite die Meldung des letzten Speicherns zurück, sobald
/// jemand das Feld berichtigt – sonst stünde „Bitte wähle einen Kunden“ noch neben dem gewählten Kunden.
/// </summary>
public sealed class FieldChanges : ComponentBase, IDisposable
{
    private EditContext? subscribed;

    [CascadingParameter]
    private EditContext? CurrentEditContext { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<FieldIdentifier> OnChanged { get; set; }

    protected override void OnParametersSet()
    {
        if (!ReferenceEquals(subscribed, CurrentEditContext))
        {
            Dispose();
            subscribed = CurrentEditContext;
            subscribed?.OnFieldChanged += OnFieldChanged;
        }
    }

    public void Dispose()
    {
        subscribed?.OnFieldChanged -= OnFieldChanged;
        subscribed = null;
    }

    private void OnFieldChanged(object? sender, FieldChangedEventArgs e) => _ = InvokeAsync(() => OnChanged.InvokeAsync(e.FieldIdentifier));
}
