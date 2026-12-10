using MimeKit;

namespace Inbooox.Core;

/// <summary>Cosa è successo a un messaggio inviato, per un destinatario.</summary>
public enum ReceiptKind { Delivered, Read, Delayed, Failed, Deleted }

public static class ReceiptKindExtensions
{
    /// <summary>Più alto = più informativo: "letto" vince su "consegnato".</summary>
    public static int Rank(this ReceiptKind k) => k switch
    {
        ReceiptKind.Read => 5, ReceiptKind.Deleted => 4, ReceiptKind.Failed => 3, ReceiptKind.Delivered => 2, _ => 1,
    };

    public static string Title(this ReceiptKind k) => k switch
    {
        ReceiptKind.Delivered => "Consegnato", ReceiptKind.Read => "Letto", ReceiptKind.Delayed => "In ritardo",
        ReceiptKind.Failed => "Non consegnato", _ => "Eliminato senza leggerlo",
    };
}

/// <summary>Una ricevuta arrivata: consegna (DSN, RFC 3464) o lettura (MDN, RFC 8098).</summary>
public sealed record ReceiptReport(string OriginalMessageId, string Recipient, ReceiptKind Kind, DateTime Date);

public sealed record ReceiptEvent(string Recipient, ReceiptKind Kind, DateTime Date);

/// <summary>Un messaggio inviato chiedendo ricevuta di consegna e/o di lettura.</summary>
public sealed class TrackedMessage
{
    /// <summary>Il Message-ID, normalizzato (minuscolo, tra &lt; &gt;).</summary>
    public string Id { get; init; } = "";
    public string AccountId { get; init; } = "";
    public string Subject { get; init; } = "";
    public DateTime SentAt { get; init; }
    public List<string> Recipients { get; init; } = [];
    public bool AskedRead { get; init; }
    public bool AskedDelivery { get; init; }
    public List<ReceiptEvent> Events { get; init; } = [];

    /// <summary>Lo stato più significativo per un destinatario (null = nessuna ricevuta ancora).</summary>
    public ReceiptEvent? StatusOf(string recipient) =>
        Events.Where(e => e.Recipient == recipient.ToLowerInvariant()).OrderByDescending(e => e.Kind.Rank()).ThenByDescending(e => e.Date).FirstOrDefault();

    /// <summary>Lo stato complessivo: il più "indietro" tra i destinatari (letto solo se l'hanno letto tutti).</summary>
    public ReceiptKind? Overall
    {
        get
        {
            var states = Recipients.Select(r => StatusOf(r)?.Kind).ToList();
            if (states.Contains(ReceiptKind.Failed)) return ReceiptKind.Failed;
            if (states.Contains(null)) return states.Any(s => s is not null) ? ReceiptKind.Delivered : null;
            return states.OfType<ReceiptKind>().OrderBy(k => k.Rank()).FirstOrDefault();
        }
    }

    public int ReadCount => Recipients.Count(r => StatusOf(r)?.Kind == ReceiptKind.Read);
}

public static class ReceiptParser
{
    public static string Normalize(string? messageId)
    {
        var t = (messageId ?? "").Trim().Trim('<', '>').ToLowerInvariant();
        return t.Length == 0 ? "" : "<" + t + ">";
    }

    private static readonly string[] Words =
    [
        "letto", "lettura", "read:", "read receipt", "return receipt", "displayed", "visualizzat", "consegn", "deliver",
        "recapit", "notifica", "notification", "ricevuta", "receipt", "undeliver", "status", "relayed", "delayed", "ritard",
    ];

    /// <summary>Indizi per decidere se vale la pena scaricare un messaggio per vedere se è una ricevuta.</summary>
    public static bool MightBeReceipt(string subject, string from)
    {
        var f = from.ToLowerInvariant();
        if (f.Contains("mailer-daemon") || f.Contains("postmaster") || f.Contains("mail delivery")) return true;
        var s = subject.ToLowerInvariant();
        return Words.Any(s.Contains);
    }

    /// <summary>"rfc822; Anna &lt;anna@x.it&gt;" → "anna@x.it"</summary>
    internal static string? Address(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return null;
        var v = field;
        var semi = v.IndexOf(';');
        if (semi >= 0) v = v[(semi + 1)..];
        v = v.Trim();
        int lt = v.IndexOf('<'), gt = v.LastIndexOf('>');
        if (lt >= 0 && gt > lt) v = v[(lt + 1)..gt];
        v = v.Trim().ToLowerInvariant();
        return v.Contains('@') ? v : null;
    }

    /// <summary>Le ricevute contenute in un messaggio (vuoto se non è una ricevuta).</summary>
    public static List<ReceiptReport> Parse(byte[] raw)
    {
        MimeMessage message;
        try { message = MimeMessage.Load(new MemoryStream(raw)); } catch { return []; }
        var entities = new List<MimeEntity>();
        void Walk(MimeEntity? e)
        {
            if (e is null) return;
            entities.Add(e);
            if (e is Multipart mp) foreach (var c in mp) Walk(c);
        }
        Walk(message.Body);
        if (!entities.Any(e => e.ContentType.IsMimeType("multipart", "report"))) return [];
        var date = message.Date == DateTimeOffset.MinValue ? DateTime.UtcNow : message.Date.UtcDateTime;

        // Il messaggio originale: dalle intestazioni allegate al report o dai riferimenti.
        var original = "";
        foreach (var e in entities.OfType<MessagePart>())
        {
            var id = e.Message?.Headers[HeaderId.MessageId];
            if (!string.IsNullOrWhiteSpace(id)) { original = id; break; }
        }
        var inReplyTo = message.Headers[HeaderId.InReplyTo] ?? "";
        var fallback = inReplyTo.Length > 0 ? inReplyTo : (message.Headers[HeaderId.References] ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";

        var result = new List<ReceiptReport>();
        if (entities.OfType<MessageDispositionNotification>().FirstOrDefault() is { } mdn)
        {
            var fields = mdn.Fields;
            var id = Normalize(fields["Original-Message-ID"] ?? (original.Length > 0 ? original : fallback));
            var who = Address(fields["Final-Recipient"]) ?? Address(fields["Original-Recipient"]) ?? message.From.Mailboxes.FirstOrDefault()?.Address?.ToLowerInvariant();
            var disposition = (fields["Disposition"] ?? "").ToLowerInvariant();
            ReceiptKind? kind = disposition.Contains("displayed") ? ReceiptKind.Read
                : disposition.Contains("deleted") ? ReceiptKind.Deleted
                : disposition.Contains("processed") || disposition.Contains("dispatched") ? ReceiptKind.Delivered : null;
            if (kind is { } k && who is not null && id.Length > 0) result.Add(new ReceiptReport(id, who, k, date));
        }
        else if (entities.OfType<MessageDeliveryStatus>().FirstOrDefault() is { } dsn)
        {
            var groups = dsn.StatusGroups;
            var envelope = groups.Count > 0 ? groups[0]["Original-Envelope-Id"] ?? "" : "";
            var id = Normalize(original.Length > 0 ? original : fallback.Length > 0 ? fallback : envelope);
            if (id.Length == 0) return [];
            foreach (var g in groups)
            {
                var action = g["Action"]?.Trim().ToLowerInvariant();
                var who = Address(g["Final-Recipient"]) ?? Address(g["Original-Recipient"]);
                if (action is null || who is null) continue;
                ReceiptKind? kind = action.StartsWith("delivered") || action.StartsWith("relayed") || action.StartsWith("expanded") ? ReceiptKind.Delivered
                    : action.StartsWith("failed") ? ReceiptKind.Failed : action.StartsWith("delayed") ? ReceiptKind.Delayed : null;
                if (kind is { } k) result.Add(new ReceiptReport(id, who, k, date));
            }
        }
        return result;
    }
}
