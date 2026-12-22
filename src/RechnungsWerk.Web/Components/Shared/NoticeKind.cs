namespace RechnungsWerk.Web.Components.Shared;

/// <summary>Art einer Meldung – bestimmt Symbol und Farbe.</summary>
public enum NoticeKind
{
    /// <summary>Etwas hat nicht geklappt.</summary>
    Error,

    /// <summary>Etwas braucht Aufmerksamkeit, ist aber kein Fehler.</summary>
    Warning,

    /// <summary>Ein Hinweis, etwa was sich noch einrichten lässt.</summary>
    Info,

    /// <summary>Es hat geklappt.</summary>
    Success,
}
