using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Components.Pages.Business;

/// <summary>
/// Grundlage der Seiten mit Firmendaten. Sie laufen als eigene Live-Komponenten: Die Anmeldeprüfung des Servers gilt nur
/// für den Abruf der Seite, nicht für die Verbindung danach. Die Seite prüft deshalb selbst – bevor sie entsteht (auch
/// wenn der Browser eine unterbrochene Verbindung fortsetzt) und sobald sich die Anmeldung ändert: Wer die Seite nicht
/// sehen darf, bekommt nichts gezeichnet, löst nichts mehr aus und wird neu geladen; dort entscheidet wieder der Server.
/// </summary>
public abstract class SignedInPage : PageBase, IHandleEvent, IDisposable
{
    private bool subscribed;
    private bool blocked;

    [Inject]
    private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;

    [Inject]
    private NavigationManager NavigationManager { get; set; } = default!;

    [Inject]
    private IAuthorizationService Authorization { get; set; } = default!;

    [Inject]
    private IAuthorizationPolicyProvider Policies { get; set; } = default!;

    public override async Task SetParametersAsync(ParameterView parameters)
    {
        // Statische Seiten prüft der Server bei jeder Anfrage; selbst prüfen müssen nur Live-Seiten.
        if (!RendererInfo.IsInteractive)
        {
            await base.SetParametersAsync(parameters);
            return;
        }

        // Die Parameter gelten nur bis zum ersten Warten – also zuerst übernehmen, dann prüfen.
        parameters.SetParameterProperties(this);
        if (!subscribed)
        {
            AuthenticationStateProvider.AuthenticationStateChanged += OnAuthenticationStateChanged;
            subscribed = true;
        }

        if (blocked || !await IsAllowedAsync(await AuthenticationStateProvider.GetAuthenticationStateAsync()))
        {
            Block();
            return;
        }

        await base.SetParametersAsync(ParameterView.Empty);
    }

    /// <summary>
    /// Wer gerade handelt – für die Dienste, die danach entscheiden, ob es erlaubt ist, und für das Protokoll.
    /// Ohne gültige Anmeldung kommt ein Konto ohne Rechte zurück; die Dienste lehnen dann ab.
    /// </summary>
    protected async Task<Actor> ActorAsync()
    {
        var state = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        return Actor.From(state.User) ?? Actor.Nobody;
    }

    /// <summary>Nach dem Ende der Anmeldung zeichnet die Seite nichts mehr neu – auch nicht aus einer laufenden Anzeige heraus.</summary>
    protected override bool ShouldRender() => !blocked;

    /// <summary>
    /// Jede Aktion der Seite kommt hier vorbei. Die Fassung von <see cref="ComponentBase"/> ist nicht erreichbar, deshalb
    /// steht ihr Ablauf noch einmal hier – mit der einen Ergänzung, dass eine gesperrte Seite nichts mehr ausführt.
    /// </summary>
    Task IHandleEvent.HandleEventAsync(EventCallbackWorkItem callback, object? arg)
    {
        if (blocked)
        {
            return Task.CompletedTask;
        }

        var task = callback.InvokeAsync(arg);
        var pending = task.Status is not (TaskStatus.RanToCompletion or TaskStatus.Canceled);
        StateHasChanged();
        return pending ? RenderWhenDoneAsync(task) : Task.CompletedTask;
    }

    public void Dispose()
    {
        if (subscribed)
        {
            AuthenticationStateProvider.AuthenticationStateChanged -= OnAuthenticationStateChanged;
        }

        OnDispose();
    }

    /// <summary>Für Seiten, die beim Schließen selbst etwas anhalten müssen, etwa eine laufende Anzeige.</summary>
    protected virtual void OnDispose()
    {
    }

    private async Task RenderWhenDoneAsync(Task task)
    {
        try
        {
            await task;
        }
        catch when (task.IsCanceled)
        {
            // Abgebrochen ist kein Fehler; alles andere meldet die Verbindung.
        }

        StateHasChanged();
    }

    private Task<bool> IsAllowedAsync(AuthenticationState state) => PageAccess.IsAllowedAsync(GetType(), state.User, Authorization, Policies);

    private void OnAuthenticationStateChanged(Task<AuthenticationState> state) =>
        _ = InvokeAsync(async () =>
        {
            if (!blocked && !await IsAllowedAsync(await state))
            {
                Block();
            }
        });

    private void Block()
    {
        blocked = true;
        try
        {
            NavigationManager.Refresh(forceReload: true);
        }
        catch (Exception ex) when (ex is JSDisconnectedException or InvalidOperationException or NavigationException)
        {
            // Der Tab ist schon zu oder noch nicht so weit: Gesperrt bleibt die Seite trotzdem.
        }
    }
}

/// <summary>
/// Darf dieses Konto diese Seite in einer Live-Verbindung sehen? Dieselben Vorgaben, die der Server beim Abruf prüft:
/// die <c>[Authorize]</c>-Angaben der Seite und die Schranke für Konten mit Einmal-Passwort.
/// </summary>
internal static class PageAccess
{
    public static async Task<bool> IsAllowedAsync(Type page, ClaimsPrincipal user, IAuthorizationService authorization, IAuthorizationPolicyProvider policies)
    {
        if (user.Identity?.IsAuthenticated != true || user.HasClaim(AppRoles.MustChangePasswordClaim, "1"))
        {
            return false;
        }

        var rules = page.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>().ToArray();
        if (rules.Length == 0)
        {
            return true;
        }

        var policy = await AuthorizationPolicy.CombineAsync(policies, rules);
        return policy is null || (await authorization.AuthorizeAsync(user, resource: null, policy)).Succeeded;
    }
}
