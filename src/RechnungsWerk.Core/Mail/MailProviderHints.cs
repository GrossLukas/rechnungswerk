namespace RechnungsWerk.Core.Mail;

/// <summary>Was man über seinen Mailanbieter wissen muss, bevor die erste Rechnung an ihm scheitert.</summary>
public static class MailProviderHints
{
    /// <summary>Hinweis zum eingetragenen Server oder <c>null</c>, wenn es nichts Besonderes zu sagen gibt.</summary>
    public static string? For(string? host) => host?.Trim().TrimEnd('.').ToLowerInvariant() switch
    {
        "smtp.office365.com" or "smtp-legacy.office365.com" =>
            "Microsoft 365 schaltet die Anmeldung mit Passwort ab Ende Januar 2027 nach und nach ab. Ein Administrator kann einzelne Postfächer " +
            "bis 31.\u00A0März 2027 davon ausnehmen lassen. Für danach brauchst du einen anderen Anbieter – oder du verschickst die Rechnungen aus " +
            "deinem Mailprogramm.",
        "smtp-mail.outlook.com" or "smtp.outlook.com" or "smtp.live.com" or "smtp.hotmail.com" =>
            "Outlook.com nimmt keine Anmeldung mit Passwort mehr an. Trag einen anderen Anbieter ein – oder verschick die Rechnungen aus deinem " +
            "Mailprogramm.",
        "smtp.gmail.com" or "smtp.googlemail.com" =>
            "Gmail verlangt hier ein App-Passwort, nicht dein normales Passwort. Du erstellst es in deinem Google-Konto, sobald dort die " +
            "Bestätigung in zwei Schritten eingeschaltet ist.",
        _ => null,
    };
}
