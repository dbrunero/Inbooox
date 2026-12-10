using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Inbooox.Core;

/// <summary>Accesso minimo a SQLite: una connessione, comandi serializzati.</summary>
public sealed class Db : IDisposable
{
    private readonly SqliteConnection _c;
    private readonly object _lock = new();

    public Db(string path)
    {
        _c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _c.Open();
        Execute("PRAGMA journal_mode=WAL");
    }

    public void Dispose() => _c.Dispose();

    private SqliteCommand Command(string sql, object?[] args)
    {
        var cmd = _c.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + (i + 1), args[i] ?? DBNull.Value);
        return cmd;
    }

    /// <summary>I parametri si scrivono $1, $2…</summary>
    public void Execute(string sql, params object?[] args)
    {
        lock (_lock) { using var cmd = Command(sql, args); cmd.ExecuteNonQuery(); }
    }

    public List<Dictionary<string, object?>> Query(string sql, params object?[] args)
    {
        lock (_lock)
        {
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            var rows = new List<Dictionary<string, object?>>();
            while (r.Read())
            {
                var row = new Dictionary<string, object?>(r.FieldCount);
                for (var i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }
    }

    public void Transaction(Action body)
    {
        lock (_lock)
        {
            using var tx = _c.BeginTransaction();
            try { body(); tx.Commit(); }
            catch { tx.Rollback(); throw; }
        }
    }
}

internal static class Row
{
    public static string S(this Dictionary<string, object?> r, string k) => r.TryGetValue(k, out var v) && v is not null ? Convert.ToString(v) ?? "" : "";
    public static int I(this Dictionary<string, object?> r, string k) => r.TryGetValue(k, out var v) && v is not null ? Convert.ToInt32(v) : 0;
    public static double D(this Dictionary<string, object?> r, string k) => r.TryGetValue(k, out var v) && v is not null ? Convert.ToDouble(v) : 0;
    public static bool B(this Dictionary<string, object?> r, string k) => r.I(k) != 0;
    public static DateTime T(this Dictionary<string, object?> r, string k) => Time.FromUnix(r.D(k));
}

public static class Time
{
    public static double ToUnix(DateTime d) => (d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d).Subtract(DateTime.UnixEpoch).TotalSeconds;
    public static DateTime FromUnix(double s) => DateTime.SpecifyKind(DateTime.UnixEpoch.AddSeconds(s), DateTimeKind.Utc);
}

/// <summary>Archivio locale: account, cartelle, intestazioni dei messaggi, eventi, contatti, spazi, regole e firme.</summary>
public sealed class MailStore : IDisposable
{
    public string Directory { get; }
    private readonly Db _db;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public MailStore(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(Path.Combine(directory, "cache"));
        System.IO.Directory.CreateDirectory(Path.Combine(directory, "spaces"));
        _db = new Db(Path.Combine(directory, "inbooox.sqlite"));
        _db.Execute("CREATE TABLE IF NOT EXISTS accounts (id TEXT PRIMARY KEY, json TEXT NOT NULL, position INTEGER NOT NULL DEFAULT 0)");
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS folders (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, path TEXT NOT NULL, name TEXT NOT NULL,
            role TEXT NOT NULL, unread INTEGER NOT NULL DEFAULT 0, total INTEGER NOT NULL DEFAULT 0, position INTEGER NOT NULL DEFAULT 0)
            """);
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS messages (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, folder_id TEXT NOT NULL, remote_id TEXT NOT NULL,
            remote_key TEXT NOT NULL, message_id TEXT NOT NULL, subject TEXT NOT NULL, from_name TEXT NOT NULL, from_email TEXT NOT NULL,
            to_json TEXT NOT NULL, cc_json TEXT NOT NULL, date REAL NOT NULL, flags INTEGER NOT NULL, snippet TEXT NOT NULL DEFAULT '',
            has_attachments INTEGER NOT NULL DEFAULT 0, size INTEGER NOT NULL DEFAULT 0, is_bulk INTEGER NOT NULL DEFAULT 0, body_text TEXT)
            """);
        _db.Execute("CREATE INDEX IF NOT EXISTS messages_folder_date ON messages (folder_id, date DESC)");
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS events (id TEXT PRIMARY KEY, title TEXT NOT NULL, start REAL NOT NULL, end REAL NOT NULL,
            all_day INTEGER NOT NULL, location TEXT NOT NULL, notes TEXT NOT NULL, color INTEGER NOT NULL DEFAULT 0)
            """);
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS contacts (id TEXT PRIMARY KEY, name TEXT NOT NULL, email TEXT NOT NULL, phone TEXT NOT NULL,
            company TEXT NOT NULL, notes TEXT NOT NULL, is_auto INTEGER NOT NULL DEFAULT 0, use_count INTEGER NOT NULL DEFAULT 0)
            """);
        _db.Execute("CREATE INDEX IF NOT EXISTS contacts_email ON contacts (email)");
        _db.Execute("CREATE TABLE IF NOT EXISTS spaces (id TEXT PRIMARY KEY, name TEXT NOT NULL, color INTEGER NOT NULL DEFAULT 0, position INTEGER NOT NULL DEFAULT 0)");
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS space_messages (id TEXT PRIMARY KEY, space_id TEXT NOT NULL, sha TEXT NOT NULL, message_id TEXT NOT NULL,
            subject TEXT NOT NULL, from_name TEXT NOT NULL, from_email TEXT NOT NULL, to_json TEXT NOT NULL, date REAL NOT NULL,
            snippet TEXT NOT NULL, has_attachments INTEGER NOT NULL, size INTEGER NOT NULL, flags INTEGER NOT NULL DEFAULT 1, body_text TEXT NOT NULL DEFAULT '')
            """);
        _db.Execute("CREATE TABLE IF NOT EXISTS rules (id TEXT PRIMARY KEY, json TEXT NOT NULL, position INTEGER NOT NULL DEFAULT 0)");
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS signatures (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, name TEXT NOT NULL, body TEXT NOT NULL,
            is_default INTEGER NOT NULL DEFAULT 0, position INTEGER NOT NULL DEFAULT 0)
            """);
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS tracked (message_id TEXT PRIMARY KEY, account_id TEXT NOT NULL, subject TEXT NOT NULL, sent_at REAL NOT NULL,
            recipients TEXT NOT NULL, ask_read INTEGER NOT NULL, ask_delivery INTEGER NOT NULL)
            """);
        _db.Execute("""
            CREATE TABLE IF NOT EXISTS receipt_events (message_id TEXT NOT NULL, recipient TEXT NOT NULL, kind TEXT NOT NULL, date REAL NOT NULL,
            PRIMARY KEY (message_id, recipient, kind))
            """);
        _db.Execute("CREATE TABLE IF NOT EXISTS receipt_sources (id TEXT PRIMARY KEY)");
        // Firme HTML (aggiunte dopo): la colonna c'è già nei database nuovi o aggiornati.
        if (!_db.Query("PRAGMA table_info(signatures)").Any(r => r.S("name") == "html"))
            _db.Execute("ALTER TABLE signatures ADD COLUMN html TEXT NOT NULL DEFAULT ''");
    }

    public void Dispose() => _db.Dispose();

    private static string ToJson<T>(T v) => JsonSerializer.Serialize(v, Json);
    private static T? FromJson<T>(string s) { try { return JsonSerializer.Deserialize<T>(s, Json); } catch { return default; } }

    // MARK: Account

    public List<Account> Accounts() =>
        _db.Query("SELECT json FROM accounts ORDER BY position, rowid").Select(r => FromJson<Account>(r.S("json"))).OfType<Account>().ToList();

    public void Save(Account a) =>
        _db.Execute("INSERT INTO accounts (id, json, position) VALUES ($1, $2, (SELECT COALESCE(MAX(position), 0) + 1 FROM accounts)) ON CONFLICT(id) DO UPDATE SET json = excluded.json",
                    a.Id, ToJson(a));

    public void DeleteAccount(string id)
    {
        foreach (var sql in new[] { "DELETE FROM messages WHERE account_id = $1", "DELETE FROM folders WHERE account_id = $1",
                                    "DELETE FROM signatures WHERE account_id = $1", "DELETE FROM accounts WHERE id = $1" })
            _db.Execute(sql, id);
    }

    // MARK: Cartelle

    public List<Folder> Folders() =>
        _db.Query("SELECT * FROM folders ORDER BY position").Select(r =>
            new Folder(r.S("account_id"), r.S("path"), r.S("name"), FolderRoleExtensions.ParseRole(r.S("role")), r.I("unread"), r.I("total"))).ToList();

    public void ReplaceFolders(string accountId, IReadOnlyList<Folder> folders)
    {
        _db.Transaction(() =>
        {
            var keep = folders.Select(f => f.Id).ToHashSet();
            foreach (var row in _db.Query("SELECT id FROM folders WHERE account_id = $1", accountId))
            {
                var id = row.S("id");
                if (keep.Contains(id)) continue;
                _db.Execute("DELETE FROM messages WHERE folder_id = $1", id);
                _db.Execute("DELETE FROM folders WHERE id = $1", id);
            }
            for (var i = 0; i < folders.Count; i++)
            {
                var f = folders[i];
                _db.Execute("""
                    INSERT INTO folders (id, account_id, path, name, role, unread, total, position) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
                    ON CONFLICT(id) DO UPDATE SET name = excluded.name, role = excluded.role, unread = excluded.unread, total = excluded.total, position = excluded.position
                    """, f.Id, f.AccountId, f.Path, f.Name, f.Role.Key(), f.Unread, f.Total, i);
            }
        });
    }

    public void AdjustUnread(string folderId, int delta) =>
        _db.Execute("UPDATE folders SET unread = MAX(0, unread + $1) WHERE id = $2", delta, folderId);

    // MARK: Messaggi

    private static MailSummary Summary(Dictionary<string, object?> r) => new()
    {
        AccountId = r.S("account_id"), FolderId = r.S("folder_id"), RemoteId = r.S("remote_id"), RemoteKey = r.S("remote_key"),
        MessageId = r.S("message_id"), Subject = r.S("subject"), From = new EmailAddress(r.S("from_name"), r.S("from_email")),
        To = FromJson<List<EmailAddress>>(r.S("to_json")) ?? [], Cc = FromJson<List<EmailAddress>>(r.S("cc_json")) ?? [],
        Date = r.T("date"), Flags = (MailFlags)r.I("flags"), Snippet = r.S("snippet"), HasAttachments = r.B("has_attachments"),
        Size = r.I("size"), IsBulk = r.B("is_bulk"),
    };

    /// <summary>Sostituisce il contenuto locale di una cartella con ciò che il server ha appena restituito.</summary>
    public void ReplaceMessages(string folderId, IReadOnlyList<MailSummary> messages)
    {
        _db.Transaction(() =>
        {
            var keep = messages.Select(m => m.Id).ToHashSet();
            foreach (var row in _db.Query("SELECT id FROM messages WHERE folder_id = $1", folderId))
                if (!keep.Contains(row.S("id"))) _db.Execute("DELETE FROM messages WHERE id = $1", row.S("id"));
            foreach (var m in messages)
                _db.Execute("""
                    INSERT INTO messages (id, account_id, folder_id, remote_id, remote_key, message_id, subject, from_name, from_email, to_json, cc_json,
                    date, flags, snippet, has_attachments, size, is_bulk) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17)
                    ON CONFLICT(id) DO UPDATE SET flags = excluded.flags, subject = excluded.subject, date = excluded.date, is_bulk = excluded.is_bulk,
                    snippet = CASE WHEN excluded.snippet != '' THEN excluded.snippet ELSE messages.snippet END,
                    has_attachments = MAX(messages.has_attachments, excluded.has_attachments)
                    """, m.Id, m.AccountId, m.FolderId, m.RemoteId, m.RemoteKey, m.MessageId, m.Subject, m.From.Name, m.From.Email,
                    ToJson(m.To), ToJson(m.Cc), Time.ToUnix(m.Date), (int)m.Flags, m.Snippet, m.HasAttachments ? 1 : 0, m.Size, m.IsBulk ? 1 : 0);
        });
    }

    public List<MailSummary> Messages(string folderId) =>
        _db.Query("SELECT * FROM messages WHERE folder_id = $1 ORDER BY date DESC", folderId).Select(Summary).ToList();

    public List<MailSummary> Messages(FolderRole role) =>
        _db.Query("SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id WHERE f.role = $1 ORDER BY m.date DESC LIMIT 3000", role.Key())
            .Select(Summary).ToList();

    /// <summary>Messaggi con (o senza) un certo contrassegno, esclusi cestino, spam, bozze e inviata.</summary>
    public List<MailSummary> Messages(MailFlags flag, bool set)
    {
        var sql = $"SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id WHERE (m.flags & $1) {(set ? "!=" : "=")} 0 AND f.role NOT IN ('trash', 'spam', 'drafts', 'sent') ORDER BY m.date DESC LIMIT 3000";
        var seen = new HashSet<string>();
        return _db.Query(sql, (int)flag).Select(Summary).Where(m => m.MessageId.Length == 0 || seen.Add(m.AccountId + m.MessageId)).ToList();
    }

    public List<MailSummary> Search(string text, string? folderId)
    {
        var like = "%" + text.Replace("%", "") + "%";
        var sql = "SELECT * FROM messages WHERE (subject LIKE $1 OR from_name LIKE $1 OR from_email LIKE $1 OR snippet LIKE $1 OR body_text LIKE $1 OR to_json LIKE $1)";
        if (folderId is not null) return _db.Query(sql + " AND folder_id = $2 ORDER BY date DESC LIMIT 1000", like, folderId).Select(Summary).ToList();
        return _db.Query(sql + " ORDER BY date DESC LIMIT 1000", like).Select(Summary).ToList();
    }

    public void UpdateFlags(string id, MailFlags flags) => _db.Execute("UPDATE messages SET flags = $1 WHERE id = $2", (int)flags, id);

    public void DeleteMessages(IEnumerable<string> ids) =>
        _db.Transaction(() => { foreach (var id in ids) _db.Execute("DELETE FROM messages WHERE id = $1", id); });

    public void SetBody(string id, string snippet, string bodyText, bool hasAttachments) =>
        _db.Execute("UPDATE messages SET snippet = $1, body_text = $2, has_attachments = $3 WHERE id = $4",
                    snippet, bodyText.Length > 20000 ? bodyText[..20000] : bodyText, hasAttachments ? 1 : 0, id);

    // MARK: Cache dei messaggi completi

    private string CachePath(string id) =>
        Path.Combine(Directory, "cache", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id))) + ".eml");

    public byte[]? CachedRaw(string id) => File.Exists(CachePath(id)) ? File.ReadAllBytes(CachePath(id)) : null;
    public void Cache(byte[] raw, string id) => File.WriteAllBytes(CachePath(id), raw);

    // MARK: Calendario

    public List<CalendarEvent> Events() =>
        _db.Query("SELECT * FROM events ORDER BY start").Select(r => new CalendarEvent
        {
            Id = r.S("id"), Title = r.S("title"), Start = r.T("start").ToLocalTime(), End = r.T("end").ToLocalTime(), AllDay = r.B("all_day"),
            Location = r.S("location"), Notes = r.S("notes"), ColorIndex = r.I("color"),
        }).ToList();

    public void Save(CalendarEvent e) =>
        _db.Execute("INSERT OR REPLACE INTO events (id, title, start, end, all_day, location, notes, color) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)",
                    e.Id, e.Title, Time.ToUnix(e.Start), Time.ToUnix(e.End), e.AllDay ? 1 : 0, e.Location, e.Notes, e.ColorIndex);

    public void DeleteEvent(string id) => _db.Execute("DELETE FROM events WHERE id = $1", id);

    // MARK: Contatti

    private static Contact ContactOf(Dictionary<string, object?> r) => new()
    {
        Id = r.S("id"), Name = r.S("name"), Email = r.S("email"), Phone = r.S("phone"), Company = r.S("company"),
        Notes = r.S("notes"), IsAuto = r.B("is_auto"), UseCount = r.I("use_count"),
    };

    public List<Contact> Contacts() =>
        _db.Query("SELECT * FROM contacts ORDER BY CASE WHEN name = '' THEN email ELSE name END COLLATE NOCASE").Select(ContactOf).ToList();

    public void Save(Contact c) =>
        _db.Execute("INSERT OR REPLACE INTO contacts (id, name, email, phone, company, notes, is_auto, use_count) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)",
                    c.Id, c.Name, c.Email, c.Phone, c.Company, c.Notes, c.IsAuto ? 1 : 0, c.UseCount);

    public void DeleteContact(string id) => _db.Execute("DELETE FROM contacts WHERE id = $1", id);

    /// <summary>Ricorda gli indirizzi incontrati nella posta, per il completamento automatico.</summary>
    public void Harvest(IEnumerable<EmailAddress> addresses)
    {
        _db.Transaction(() =>
        {
            foreach (var a in addresses.Where(a => a.Email.Contains('@')))
            {
                var email = a.Email.ToLowerInvariant();
                var existing = _db.Query("SELECT id FROM contacts WHERE email = $1 COLLATE NOCASE LIMIT 1", email).FirstOrDefault();
                if (existing is not null)
                    _db.Execute("UPDATE contacts SET use_count = use_count + 1, name = CASE WHEN name = '' THEN $1 ELSE name END WHERE id = $2", a.Name, existing.S("id"));
                else
                    _db.Execute("INSERT INTO contacts (id, name, email, phone, company, notes, is_auto, use_count) VALUES ($1, $2, $3, '', '', '', 1, 1)",
                                Guid.NewGuid().ToString(), a.Name, email);
            }
        });
    }

    public List<Contact> SuggestContacts(string prefix, int limit = 6)
    {
        var like = "%" + prefix.Replace("%", "") + "%";
        return _db.Query("SELECT * FROM contacts WHERE name LIKE $1 OR email LIKE $1 ORDER BY is_auto, use_count DESC LIMIT $2", like, limit).Select(ContactOf).ToList();
    }

    // MARK: Spazi

    public List<MailSpace> Spaces() =>
        _db.Query("SELECT * FROM spaces ORDER BY position, rowid").Select(r => new MailSpace { Id = r.S("id"), Name = r.S("name"), ColorIndex = r.I("color") }).ToList();

    public void Save(MailSpace s) =>
        _db.Execute("INSERT INTO spaces (id, name, color, position) VALUES ($1, $2, $3, (SELECT COALESCE(MAX(position), 0) + 1 FROM spaces)) ON CONFLICT(id) DO UPDATE SET name = excluded.name, color = excluded.color",
                    s.Id, s.Name, s.ColorIndex);

    private string SpaceFile(string sha) => Path.Combine(Directory, "spaces", sha + ".eml");

    private void RemoveOrphanSpaceFiles(IEnumerable<string> shas)
    {
        foreach (var sha in shas)
            if (_db.Query("SELECT 1 FROM space_messages WHERE sha = $1 LIMIT 1", sha).Count == 0 && File.Exists(SpaceFile(sha))) File.Delete(SpaceFile(sha));
    }

    public void DeleteSpace(string id)
    {
        var shas = _db.Query("SELECT sha FROM space_messages WHERE space_id = $1", id).Select(r => r.S("sha")).ToList();
        _db.Execute("DELETE FROM space_messages WHERE space_id = $1", id);
        _db.Execute("DELETE FROM spaces WHERE id = $1", id);
        RemoveOrphanSpaceFiles(shas);
    }

    public Dictionary<string, int> SpaceCounts() =>
        _db.Query("SELECT space_id, COUNT(*) AS n FROM space_messages GROUP BY space_id").ToDictionary(r => r.S("space_id"), r => r.I("n"));

    /// <summary>Salva nello spazio una copia locale del messaggio. Restituisce false se c'era già.</summary>
    public bool AddToSpace(string spaceId, byte[] raw)
    {
        var sha = Convert.ToHexStringLower(SHA256.HashData(raw));
        var id = spaceId + "|" + sha;
        if (_db.Query("SELECT 1 FROM space_messages WHERE id = $1", id).Count > 0) return false;
        File.WriteAllBytes(SpaceFile(sha), raw);
        var p = new ParsedMessage(raw);
        var text = p.PlainText;
        _db.Execute("INSERT INTO space_messages (id, space_id, sha, message_id, subject, from_name, from_email, to_json, date, snippet, has_attachments, size, flags, body_text) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, 1, $13)",
                    id, spaceId, sha, p.MessageId, p.Subject, p.From.Name, p.From.Email, ToJson(p.To), Time.ToUnix(p.Date ?? DateTime.UtcNow),
                    p.Snippet, p.HasRealAttachments ? 1 : 0, raw.Length, text.Length > 20000 ? text[..20000] : text);
        return true;
    }

    public List<MailSummary> SpaceMessages(string spaceId, string search = "")
    {
        var sql = "SELECT * FROM space_messages WHERE space_id = $1";
        var rows = search.Length == 0
            ? _db.Query(sql + " ORDER BY date DESC", spaceId)
            : _db.Query(sql + " AND (subject LIKE $2 OR from_name LIKE $2 OR from_email LIKE $2 OR body_text LIKE $2) ORDER BY date DESC", spaceId, "%" + search.Replace("%", "") + "%");
        return rows.Select(r => new MailSummary
        {
            AccountId = "space", FolderId = "space|" + spaceId, RemoteId = r.S("sha"), RemoteKey = "space|" + r.S("sha"),
            MessageId = r.S("message_id"), Subject = r.S("subject"), From = new EmailAddress(r.S("from_name"), r.S("from_email")),
            To = FromJson<List<EmailAddress>>(r.S("to_json")) ?? [], Date = r.T("date"), Flags = (MailFlags)r.I("flags"),
            Snippet = r.S("snippet"), HasAttachments = r.B("has_attachments"), Size = r.I("size"),
        }).ToList();
    }

    public byte[]? SpaceRaw(string sha) => File.Exists(SpaceFile(sha)) ? File.ReadAllBytes(SpaceFile(sha)) : null;

    public void RemoveFromSpace(string spaceId, IEnumerable<string> shas)
    {
        var list = shas.ToList();
        foreach (var sha in list) _db.Execute("DELETE FROM space_messages WHERE id = $1", spaceId + "|" + sha);
        RemoveOrphanSpaceFiles(list);
    }

    public void SetSpaceFlags(string spaceId, string sha, MailFlags flags) =>
        _db.Execute("UPDATE space_messages SET flags = $1 WHERE id = $2", (int)flags, spaceId + "|" + sha);

    // MARK: Regole

    public List<MailRule> Rules() =>
        _db.Query("SELECT json FROM rules ORDER BY position, rowid").Select(r => FromJson<MailRule>(r.S("json"))).OfType<MailRule>().ToList();

    public void Save(MailRule rule) =>
        _db.Execute("INSERT INTO rules (id, json, position) VALUES ($1, $2, (SELECT COALESCE(MAX(position), 0) + 1 FROM rules)) ON CONFLICT(id) DO UPDATE SET json = excluded.json",
                    rule.Id, ToJson(rule));

    public void DeleteRule(string id) => _db.Execute("DELETE FROM rules WHERE id = $1", id);

    // MARK: Ricevute

    private static string KindName(ReceiptKind k) => k.ToString().ToLowerInvariant();

    /// <summary>Ricorda un messaggio inviato con richiesta di ricevuta, per collegarci le ricevute che arriveranno.</summary>
    public void Track(TrackedMessage m) =>
        _db.Execute("INSERT OR REPLACE INTO tracked (message_id, account_id, subject, sent_at, recipients, ask_read, ask_delivery) VALUES ($1, $2, $3, $4, $5, $6, $7)",
                    m.Id, m.AccountId, m.Subject, Time.ToUnix(m.SentAt), ToJson(m.Recipients), m.AskedRead ? 1 : 0, m.AskedDelivery ? 1 : 0);

    public List<TrackedMessage> TrackedMessages()
    {
        var events = new Dictionary<string, List<ReceiptEvent>>();
        foreach (var r in _db.Query("SELECT * FROM receipt_events"))
        {
            if (!Enum.TryParse<ReceiptKind>(r.S("kind"), true, out var kind)) continue;
            var id = r.S("message_id");
            if (!events.TryGetValue(id, out var list)) events[id] = list = [];
            list.Add(new ReceiptEvent(r.S("recipient"), kind, r.T("date")));
        }
        return _db.Query("SELECT * FROM tracked ORDER BY sent_at DESC").Select(r => new TrackedMessage
        {
            Id = r.S("message_id"), AccountId = r.S("account_id"), Subject = r.S("subject"), SentAt = r.T("sent_at"),
            Recipients = FromJson<List<string>>(r.S("recipients")) ?? [], AskedRead = r.I("ask_read") == 1, AskedDelivery = r.I("ask_delivery") == 1,
            Events = events.GetValueOrDefault(r.S("message_id")) ?? [],
        }).ToList();
    }

    public void DeleteTracked(string id)
    {
        _db.Execute("DELETE FROM tracked WHERE message_id = $1", id);
        _db.Execute("DELETE FROM receipt_events WHERE message_id = $1", id);
    }

    /// <summary>Registra una ricevuta se riguarda un messaggio tracciato. Restituisce true se è una novità.</summary>
    public bool Record(ReceiptReport r)
    {
        if (_db.Query("SELECT 1 FROM tracked WHERE message_id = $1", r.OriginalMessageId).Count == 0) return false;
        if (_db.Query("SELECT 1 FROM receipt_events WHERE message_id = $1 AND recipient = $2 AND kind = $3", r.OriginalMessageId, r.Recipient, KindName(r.Kind)).Count > 0) return false;
        _db.Execute("INSERT INTO receipt_events (message_id, recipient, kind, date) VALUES ($1, $2, $3, $4)", r.OriginalMessageId, r.Recipient, KindName(r.Kind), Time.ToUnix(r.Date));
        return true;
    }

    public bool IsReceiptSourceChecked(string id) => _db.Query("SELECT 1 FROM receipt_sources WHERE id = $1", id).Count > 0;
    public void MarkReceiptSourceChecked(string id) => _db.Execute("INSERT OR IGNORE INTO receipt_sources (id) VALUES ($1)", id);

    // MARK: Firme

    public List<MailSignature> Signatures() =>
        _db.Query("SELECT * FROM signatures ORDER BY position, rowid").Select(r =>
            new MailSignature { Id = r.S("id"), AccountId = r.S("account_id"), Name = r.S("name"), Text = r.S("body"), Html = r.S("html") }).ToList();

    public void Save(MailSignature s) =>
        _db.Execute("""
            INSERT INTO signatures (id, account_id, name, body, html, position) VALUES ($1, $2, $3, $4, $5, (SELECT COALESCE(MAX(position), 0) + 1 FROM signatures))
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, body = excluded.body, html = excluded.html
            """, s.Id, s.AccountId, s.Name, s.Text, s.Html);

    public void DeleteSignature(string id) => _db.Execute("DELETE FROM signatures WHERE id = $1", id);

    /// <summary>Firma predefinita per ogni casella: identificativo della casella → identificativo della firma.</summary>
    public Dictionary<string, string> DefaultSignatures() =>
        _db.Query("SELECT account_id, id FROM signatures WHERE is_default = 1").ToDictionary(r => r.S("account_id"), r => r.S("id"));

    /// <summary>null = nessuna firma predefinita per quella casella.</summary>
    public void SetDefaultSignature(string accountId, string? signatureId) =>
        _db.Execute("UPDATE signatures SET is_default = CASE WHEN id = $1 THEN 1 ELSE 0 END WHERE account_id = $2", signatureId ?? "", accountId);
}
