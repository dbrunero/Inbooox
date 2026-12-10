using System.Text.Json.Serialization;

namespace Inbooox.Core;

public enum AccountKind { Imap, Gmail, Demo }
public enum ConnectionSecurity { Tls, StartTls, None }

public sealed class Account
{
    public string Id { get; set; } = Guid.NewGuid().ToString().ToUpperInvariant();
    public AccountKind Kind { get; set; }
    /// <summary>Nome mostrato nella barra laterale.</summary>
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>Nome usato come mittente.</summary>
    public string DisplayName { get; set; } = "";
    public string Username { get; set; } = "";
    public string ImapHost { get; set; } = "";
    public int ImapPort { get; set; } = 993;
    public ConnectionSecurity ImapSecurity { get; set; } = ConnectionSecurity.Tls;
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 465;
    public ConnectionSecurity SmtpSecurity { get; set; } = ConnectionSecurity.Tls;
    public string GmailClientId { get; set; } = "";
    public int ColorIndex { get; set; }

    [JsonIgnore] public EmailAddress Sender => new(DisplayName, Email);
    [JsonIgnore] public string LoginName => string.IsNullOrWhiteSpace(Username) ? Email : Username;

    public Account Clone() => (Account)MemberwiseClone();
}

/// <summary>Ruolo di una cartella. I nomi coincidono con quelli usati dalla versione Mac negli archivi.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FolderRole>))]
public enum FolderRole
{
    [JsonStringEnumMemberName("inbox")] Inbox,
    [JsonStringEnumMemberName("starred")] Starred,
    [JsonStringEnumMemberName("sent")] Sent,
    [JsonStringEnumMemberName("drafts")] Drafts,
    [JsonStringEnumMemberName("archive")] Archive,
    [JsonStringEnumMemberName("spam")] Spam,
    [JsonStringEnumMemberName("trash")] Trash,
    [JsonStringEnumMemberName("other")] Other,
}

public static class FolderRoleExtensions
{
    public static string Key(this FolderRole r) => r.ToString().ToLowerInvariant();
    public static FolderRole ParseRole(string s) => Enum.TryParse<FolderRole>(s, true, out var r) ? r : FolderRole.Other;
}

public sealed record Folder(string AccountId, string Path, string Name, FolderRole Role, int Unread = 0, int Total = 0)
{
    public string Id => AccountId + "|" + Path;
    public Folder With(FolderRole role) => this with { Role = role };
}

/// <summary>Contrassegni di un messaggio: stessi valori numerici della versione Mac.</summary>
[Flags]
public enum MailFlags
{
    None = 0,
    Seen = 1,
    Flagged = 2,
    Answered = 4,
    Draft = 8,
    Deleted = 16,
}

public sealed record EmailAddress(string Name, string Email)
{
    public EmailAddress(string email) : this("", email) { }
    public string Display => string.IsNullOrWhiteSpace(Name) ? Email : Name;
    public string Full => string.IsNullOrWhiteSpace(Name) ? Email : $"{Name} <{Email}>";
}

public sealed record MailSummary
{
    public required string AccountId { get; init; }
    public required string FolderId { get; init; }
    /// <summary>UID IMAP o id del messaggio Gmail.</summary>
    public required string RemoteId { get; init; }
    /// <summary>Chiave stabile usata dal backup per non riscaricare lo stesso messaggio.</summary>
    public required string RemoteKey { get; init; }
    public string MessageId { get; init; } = "";
    public string Subject { get; init; } = "";
    public EmailAddress From { get; init; } = new("");
    public IReadOnlyList<EmailAddress> To { get; init; } = [];
    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];
    public DateTime Date { get; init; }
    public MailFlags Flags { get; init; }
    public string Snippet { get; init; } = "";
    public bool HasAttachments { get; init; }
    public int Size { get; init; }
    /// <summary>Newsletter, notifiche automatiche e simili: finiscono in "Altro".</summary>
    public bool IsBulk { get; init; }

    public string Id => FolderId + "|" + RemoteId;
    public bool IsUnread => !Flags.HasFlag(MailFlags.Seen);
}

public sealed record FetchQuery(int? Limit = null, DateTime? Since = null, DateTime? Before = null, bool FlaggedOnly = false, bool UnreadOnly = false);
public sealed record MessageRef(string RemoteId, string RemoteKey);
public sealed record MessageState(MailFlags Flags, int Size);

public sealed class MailException(string message) : Exception(message);

/// <summary>Ogni tipo di account (IMAP, Gmail, demo) espone le stesse operazioni.</summary>
public interface IMailProvider
{
    Account Account { get; }
    Task<IReadOnlyList<Folder>> ListFoldersAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MailSummary>> FetchSummariesAsync(Folder folder, FetchQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<MessageRef>> ListRefsAsync(Folder folder, FetchQuery query, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, MessageState>> FetchStatesAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default);
    Task<byte[]> FetchRawAsync(Folder folder, string remoteId, CancellationToken ct = default);
    Task SetFlagsAsync(Folder folder, IReadOnlyList<string> remoteIds, MailFlags add, MailFlags remove, CancellationToken ct = default);
    Task MoveAsync(Folder folder, IReadOnlyList<string> remoteIds, Folder to, CancellationToken ct = default);
    /// <summary>Fuori dal cestino sposta nel cestino; dentro il cestino elimina definitivamente.</summary>
    Task TrashAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default);
    Task ArchiveAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default);
    Task AppendAsync(byte[] raw, Folder to, MailFlags flags, DateTime? date, CancellationToken ct = default);
    Task<Folder> CreateFolderAsync(string name, CancellationToken ct = default);
    Task<ISet<string>> ExistingMessageIdsAsync(Folder folder, ISet<string> among, CancellationToken ct = default);
    /// <returns>false se era richiesta la ricevuta di consegna ma questo account non può chiederla.</returns>
    Task<bool> SendAsync(byte[] raw, string from, IReadOnlyList<string> recipients, bool deliveryReceipt, CancellationToken ct = default);
}

/// <summary>Dove l'app conserva password e token (su Windows: cifrati con DPAPI).</summary>
public interface ISecretStore
{
    string? Get(string key);
    void Set(string key, string value);
    void Remove(string key);
}

public static class SecretKeys
{
    public static string Password(string accountId) => "password-" + accountId;
    public static string GmailRefresh(string accountId) => "gmail-refresh-" + accountId;
    public static string GmailSecret(string accountId) => "gmail-secret-" + accountId;
}

public sealed class MemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _values = [];
    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;
    public void Set(string key, string value) { if (string.IsNullOrEmpty(value)) _values.Remove(key); else _values[key] = value; }
    public void Remove(string key) => _values.Remove(key);
}

public enum MailPriority { High, Normal, Low }

public static class MailPriorityExtensions
{
    public static string Title(this MailPriority p) => p switch { MailPriority.High => "Alta", MailPriority.Low => "Bassa", _ => "Normale" };
}

/// <summary>Una firma di una casella di posta. Ogni casella può averne più d'una, con una predefinita.</summary>
public sealed class MailSignature
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string AccountId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>La firma in testo semplice. Per una firma HTML è la sua versione testuale, usata nei messaggi senza formattazione.</summary>
    public string Text { get; set; } = "";
    /// <summary>La firma in HTML, con le immagini incorporate come data: (vuota = firma solo testo).</summary>
    public string Html { get; set; } = "";

    public bool IsHtml => Html.Length > 0;
    /// <summary>L'HTML della firma, anche per quelle solo testo.</summary>
    public string HtmlContent => IsHtml ? Html : HtmlMail.Escape(Text);
    public MailSignature Clone() => (MailSignature)MemberwiseClone();
}

/// <summary>Raccoglitore locale per progetto: contiene copie di messaggi di qualsiasi account.</summary>
public sealed class MailSpace
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public int ColorIndex { get; set; }
    public string FolderId => "space|" + Id;
}

public enum RuleField { From, To, Subject }
public enum RuleAction { Move, Space, MarkRead, Flag }

/// <summary>Regola automatica applicata ai nuovi messaggi in arrivo.</summary>
public sealed class MailRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public bool Enabled { get; set; } = true;
    /// <summary>Vuoto = vale per tutti gli account.</summary>
    public string AccountId { get; set; } = "";
    public RuleField Field { get; set; } = RuleField.From;
    public string Contains { get; set; } = "";
    public RuleAction Action { get; set; } = RuleAction.Move;
    public string FolderPath { get; set; } = "";
    public string SpaceId { get; set; } = "";

    public bool Matches(MailSummary m)
    {
        var needle = Contains.Trim().ToLowerInvariant();
        if (!Enabled || needle.Length == 0 || (AccountId.Length > 0 && AccountId != m.AccountId)) return false;
        static string Of(EmailAddress a) => (a.Name + " " + a.Email).ToLowerInvariant();
        return Field switch
        {
            RuleField.From => Of(m.From).Contains(needle),
            RuleField.To => m.To.Concat(m.Cc).Any(a => Of(a).Contains(needle)),
            _ => m.Subject.ToLowerInvariant().Contains(needle),
        };
    }

    public MailRule Clone() => (MailRule)MemberwiseClone();
}

public static class SignatureInsertion
{
    /// <summary>Il blocco che finisce nel testo per una firma.</summary>
    public static string Block(string text) => string.IsNullOrEmpty(text) ? "" : "\n\n" + text;

    /// <summary>
    /// Sostituisce nel testo il blocco di firma precedente con quello nuovo. Se il precedente non è più intatto
    /// al suo posto, il nuovo va prima del testo citato o, in mancanza, in fondo.
    /// </summary>
    public static string Apply(string newBlock, string oldBlock, string body, string quote)
    {
        var at = Locate(oldBlock, body, quote);
        if (at >= 0) return body[..at] + newBlock + body[(at + oldBlock.Length)..];
        if (newBlock.Length == 0) return body;
        if (quote.Length > 0)
        {
            var q = body.IndexOf(quote, StringComparison.Ordinal);
            if (q >= 0) return body.Insert(q, newBlock);
        }
        return body + newBlock;
    }

    /// <summary>Dove si trova la firma inserita (-1 se non c'è più intatta al suo posto: in fondo, o subito prima della citazione).</summary>
    public static int Locate(string block, string body, string quote)
    {
        if (block.Length == 0) return -1;
        if (quote.Length > 0)
        {
            var i = body.LastIndexOf(block + quote, StringComparison.Ordinal);
            if (i >= 0) return i;
        }
        return body.EndsWith(block, StringComparison.Ordinal) ? body.Length - block.Length : -1;
    }

    /// <summary>Il blocco di firma in un messaggio HTML.</summary>
    public static string HtmlBlock(string signatureHtml) =>
        signatureHtml.Length == 0 ? "" : "<br>\n<br>\n<div class=\"inbooox-signature\">" + signatureHtml + "</div>";

    /// <summary>Converte il testo di un messaggio (da semplice a HTML o viceversa) tenendo al suo posto la firma,
    /// sostituita con la sua versione nel nuovo formato. Restituisce anche il blocco di firma inserito.</summary>
    public static (string Body, string Block) Convert(string body, string oldBlock, string quote, string newBlock, Func<string, string> transform)
    {
        var at = Locate(oldBlock, body, quote);
        if (at < 0) return (transform(body), "");
        return (transform(body[..at]) + newBlock + transform(body[(at + oldBlock.Length)..]), newBlock);
    }
}

public sealed class CalendarEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "";
    public DateTime Start { get; set; }
    /// <summary>Per gli eventi di un giorno intero è la mezzanotte del giorno successivo all'ultimo.</summary>
    public DateTime End { get; set; }
    public bool AllDay { get; set; }
    public string Location { get; set; } = "";
    public string Notes { get; set; } = "";
    public int ColorIndex { get; set; }

    public bool OccursOn(DateTime day)
    {
        var start = day.Date;
        var end = start.AddDays(1);
        return Start < end && (AllDay ? End > start : End >= start);
    }

    public CalendarEvent Clone() => (CalendarEvent)MemberwiseClone();
}

public sealed class Contact
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Company { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Raccolto automaticamente dalla posta, non ancora salvato dall'utente.</summary>
    public bool IsAuto { get; set; }
    public int UseCount { get; set; }
    public string Display => string.IsNullOrWhiteSpace(Name) ? Email : Name;
    public Contact Clone() => (Contact)MemberwiseClone();
}

public static class ListExtensions
{
    public static IEnumerable<List<T>> Chunked<T>(this IEnumerable<T> source, int size)
    {
        var chunk = new List<T>(size);
        foreach (var item in source)
        {
            chunk.Add(item);
            if (chunk.Count == size) { yield return chunk; chunk = new List<T>(size); }
        }
        if (chunk.Count > 0) yield return chunk;
    }
}
