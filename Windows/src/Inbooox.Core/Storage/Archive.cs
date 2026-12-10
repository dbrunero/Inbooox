using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inbooox.Core;

// L'archivio usa lo stesso formato della versione Mac: una cartella creata su un Mac si apre su Windows e viceversa.

/// <summary>Date come le scrive la versione Mac: ISO 8601 in UTC, senza frazioni di secondo.</summary>
public sealed class IsoDateConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTime.Parse(reader.GetString() ?? "", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue((value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
}

internal static class ArchiveJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new IsoDateConverter() },
    };
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Read<T>(string text) => JsonSerializer.Deserialize<T>(text, Options);
}

/// <summary>Cosa includere in un backup.</summary>
public sealed class BackupOptions
{
    [JsonPropertyName("folderIDs")] public List<string> FolderIds { get; set; } = [];
    [JsonPropertyName("since")] public DateTime? Since { get; set; }
    [JsonPropertyName("before")] public DateTime? Before { get; set; }
    [JsonPropertyName("onlyFlagged")] public bool OnlyFlagged { get; set; }
    [JsonPropertyName("onlyUnread")] public bool OnlyUnread { get; set; }
    /// <summary>Salta i messaggi più grandi di questa dimensione; null = nessun limite.</summary>
    [JsonPropertyName("maxSizeMB")] public int? MaxSizeMb { get; set; }
    [JsonPropertyName("note")] public string Note { get; set; } = "";
}

/// <summary>Un messaggio com'era al momento dello snapshot: dove stava, con quali contrassegni.</summary>
public sealed class SnapshotEntry
{
    [JsonPropertyName("accountID")] public string AccountId { get; set; } = "";
    [JsonPropertyName("accountEmail")] public string AccountEmail { get; set; } = "";
    [JsonPropertyName("accountName")] public string AccountName { get; set; } = "";
    [JsonPropertyName("folderPath")] public string FolderPath { get; set; } = "";
    [JsonPropertyName("folderName")] public string FolderName { get; set; } = "";
    [JsonPropertyName("folderRole")] public FolderRole FolderRole { get; set; }
    [JsonPropertyName("remoteKey")] public string RemoteKey { get; set; } = "";
    [JsonPropertyName("messageID")] public string MessageId { get; set; } = "";
    [JsonPropertyName("subject")] public string Subject { get; set; } = "";
    [JsonPropertyName("fromName")] public string FromName { get; set; } = "";
    [JsonPropertyName("fromEmail")] public string FromEmail { get; set; } = "";
    [JsonPropertyName("date")] public DateTime Date { get; set; }
    [JsonPropertyName("flags")] public MailFlags Flags { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("hasAttachments")] public bool HasAttachments { get; set; }
    /// <summary>Identificativo sul server al momento del backup (serve per l'archiviazione).</summary>
    [JsonPropertyName("remoteID")] public string? RemoteId { get; set; }

    [JsonIgnore] public string Id => AccountId + "|" + FolderPath + "|" + RemoteKey;
    [JsonIgnore] public string FolderKey => AccountId + "|" + FolderPath;
}

public sealed class SnapshotInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("createdAt")] public DateTime CreatedAt { get; set; }
    [JsonPropertyName("note")] public string Note { get; set; } = "";
    [JsonPropertyName("messageCount")] public int MessageCount { get; set; }
    /// <summary>Messaggi scaricati per la prima volta in questo snapshot (gli altri erano già nell'archivio).</summary>
    [JsonPropertyName("newObjects")] public int NewObjects { get; set; }
    [JsonPropertyName("bytesAdded")] public long BytesAdded { get; set; }
    [JsonPropertyName("totalBytes")] public long TotalBytes { get; set; }
    [JsonPropertyName("accounts")] public List<string> Accounts { get; set; } = [];
    [JsonPropertyName("folderCount")] public int FolderCount { get; set; }
    [JsonPropertyName("skipped")] public int Skipped { get; set; }
    [JsonPropertyName("failed")] public int Failed { get; set; }
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
    [JsonPropertyName("isImport")] public bool IsImport { get; set; }
    [JsonPropertyName("summary")] public string Summary { get; set; } = "";
    [JsonPropertyName("isAutomatic")] public bool? IsAutomatic { get; set; }
    /// <summary>Snapshot creato archiviando posta vecchia (i messaggi restano anche sul server).</summary>
    [JsonPropertyName("isArchival")] public bool? IsArchival { get; set; }
    /// <summary>Nome dell'archivio da cui lo snapshot è stato importato (null = creato qui).</summary>
    [JsonPropertyName("importedFrom")] public string? ImportedFrom { get; set; }
}

public sealed class Snapshot
{
    [JsonPropertyName("info")] public SnapshotInfo Info { get; set; } = new();
    [JsonPropertyName("options")] public BackupOptions Options { get; set; } = new();
    [JsonPropertyName("entries")] public List<SnapshotEntry> Entries { get; set; } = [];
}

/// <summary>Carta d'identità di un archivio: permette di riconoscerlo e ricollegarlo da un'altra installazione.</summary>
public sealed class ArchiveManifest
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString().ToUpperInvariant();
    [JsonPropertyName("name")] public string Name { get; set; } = "Archivio Inbooox";
    [JsonPropertyName("createdAt")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class ArchiveReport
{
    public int Objects { get; set; }
    public long Bytes { get; set; }
    public int Snapshots { get; set; }
    public List<string> Corrupted { get; } = [];
    /// <summary>Messaggi citati da uno snapshot ma assenti su disco.</summary>
    public int Missing { get; set; }
    public int Reindexed { get; set; }
    public bool IsHealthy => Corrupted.Count == 0 && Missing == 0;
}

internal sealed class IndexRecord
{
    [JsonPropertyName("sha")] public string Sha { get; set; } = "";
    [JsonPropertyName("messageID")] public string MessageId { get; set; } = "";
    [JsonPropertyName("subject")] public string Subject { get; set; } = "";
    [JsonPropertyName("fromName")] public string FromName { get; set; } = "";
    [JsonPropertyName("fromEmail")] public string FromEmail { get; set; } = "";
    [JsonPropertyName("date")] public DateTime Date { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("hasAttachments")] public bool HasAttachments { get; set; }
}

/// <summary>
/// Cartella di backup. I messaggi sono file .eml indirizzati per contenuto (SHA-256):
/// uno stesso messaggio presente in più snapshot occupa spazio una volta sola.
/// </summary>
public sealed class BackupRepository : IDisposable
{
    public string Root { get; }
    public ArchiveManifest Manifest { get; private set; }
    private readonly Db? _search;
    private readonly object _lock = new();

    public BackupRepository(string root)
    {
        Root = root;
        Directory.CreateDirectory(Path.Combine(root, "objects"));
        Directory.CreateDirectory(Path.Combine(root, "snapshots"));
        var manifestPath = Path.Combine(root, "archive.json");
        ArchiveManifest? m = null;
        try { if (File.Exists(manifestPath)) m = ArchiveJson.Read<ArchiveManifest>(File.ReadAllText(manifestPath)); } catch { }
        if (m is null) { m = new ArchiveManifest(); File.WriteAllText(manifestPath, ArchiveJson.Write(m)); }
        Manifest = m;
        try
        {
            _search = new Db(Path.Combine(root, "search.sqlite"));
            _search.Execute("PRAGMA synchronous=NORMAL");
            _search.Execute("CREATE TABLE IF NOT EXISTS messages (sha TEXT PRIMARY KEY, entry TEXT NOT NULL, subject TEXT NOT NULL, sender TEXT NOT NULL, recipients TEXT NOT NULL, body TEXT NOT NULL, date REAL NOT NULL)");
        }
        catch { _search = null; }
    }

    public void Dispose() => _search?.Dispose();

    /// <summary>Una cartella è un archivio Inbooox se contiene "snapshots" e "objects".</summary>
    public static bool LooksLikeArchive(string path) =>
        Directory.Exists(Path.Combine(path, "snapshots")) && Directory.Exists(Path.Combine(path, "objects"));

    public void Rename(string name)
    {
        Manifest.Name = name;
        File.WriteAllText(Path.Combine(Root, "archive.json"), ArchiveJson.Write(Manifest));
    }

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    internal string ObjectPath(string sha) => Path.Combine(Root, "objects", sha[..2], sha + ".eml");

    public bool Has(string sha) => File.Exists(ObjectPath(sha));

    public (string Sha, bool IsNew) Store(byte[] raw)
    {
        var sha = Sha256(raw);
        var path = ObjectPath(sha);
        if (File.Exists(path)) return (sha, false);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, raw);
        File.Move(tmp, path, true);
        return (sha, true);
    }

    public byte[] Data(string sha)
    {
        var data = File.ReadAllBytes(ObjectPath(sha));
        if (Sha256(data) != sha) throw new MailException($"Il file di backup {sha[..12]}… è danneggiato.");
        return data;
    }

    private string IndexPath => Path.Combine(Root, "index.json");

    internal Dictionary<string, IndexRecord> LoadIndex()
    {
        lock (_lock)
        {
            try { return File.Exists(IndexPath) ? ArchiveJson.Read<Dictionary<string, IndexRecord>>(File.ReadAllText(IndexPath)) ?? [] : []; }
            catch { return []; }
        }
    }

    internal void SaveIndex(Dictionary<string, IndexRecord> index)
    {
        lock (_lock) File.WriteAllText(IndexPath, ArchiveJson.Write(index));
    }

    private string SnapshotPath(string id, bool info) => Path.Combine(Root, "snapshots", id + (info ? ".info.json" : ".json"));

    public void Save(Snapshot snapshot)
    {
        File.WriteAllText(SnapshotPath(snapshot.Info.Id, false), ArchiveJson.Write(snapshot));
        File.WriteAllText(SnapshotPath(snapshot.Info.Id, true), ArchiveJson.Write(snapshot.Info));
    }

    public List<SnapshotInfo> Snapshots() =>
        Directory.EnumerateFiles(Path.Combine(Root, "snapshots"), "*.info.json")
            .Select(f => { try { return ArchiveJson.Read<SnapshotInfo>(File.ReadAllText(f)); } catch { return null; } })
            .OfType<SnapshotInfo>().OrderByDescending(s => s.CreatedAt).ToList();

    public Snapshot Load(string id) =>
        ArchiveJson.Read<Snapshot>(File.ReadAllText(SnapshotPath(id, false))) ?? throw new MailException("Snapshot illeggibile.");

    /// <summary>Elimina uno snapshot e i messaggi che nessun altro snapshot usa più. Restituisce i byte liberati.</summary>
    public long Delete(string id)
    {
        File.Delete(SnapshotPath(id, false));
        File.Delete(SnapshotPath(id, true));
        var referenced = new HashSet<string>();
        foreach (var info in Snapshots()) foreach (var e in Load(info.Id).Entries) referenced.Add(e.Sha256);
        long freed = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "objects"), "*.eml", SearchOption.AllDirectories).ToList())
        {
            if (referenced.Contains(Path.GetFileNameWithoutExtension(file))) continue;
            freed += new FileInfo(file).Length;
            File.Delete(file);
        }
        SaveIndex(LoadIndex().Where(kv => referenced.Contains(kv.Value.Sha)).ToDictionary());
        foreach (var sha in IndexedShas()) if (!referenced.Contains(sha)) _search?.Execute("DELETE FROM messages WHERE sha = $1", sha);
        return freed;
    }

    // MARK: Indice di ricerca

    internal HashSet<string> IndexedShas() => _search?.Query("SELECT sha FROM messages").Select(r => r.S("sha")).ToHashSet() ?? [];

    /// <summary>Registra un messaggio nell'indice. Senza testo aggiorna solo posizione e contrassegni.</summary>
    internal void Index(SnapshotEntry entry, ParsedMessage? parsed)
    {
        if (_search is null) return;
        var json = ArchiveJson.Write(entry);
        if (parsed is not null)
        {
            var body = parsed.PlainText;
            _search.Execute("""
                INSERT INTO messages (sha, entry, subject, sender, recipients, body, date) VALUES ($1, $2, $3, $4, $5, $6, $7)
                ON CONFLICT(sha) DO UPDATE SET entry = excluded.entry, subject = excluded.subject, sender = excluded.sender,
                recipients = excluded.recipients, body = excluded.body, date = excluded.date
                """, entry.Sha256, json, parsed.Subject, parsed.From.Full, string.Join(", ", parsed.To.Concat(parsed.Cc).Select(a => a.Full)),
                body.Length > 30000 ? body[..30000] : body, Time.ToUnix(entry.Date));
        }
        else
        {
            _search.Execute("UPDATE messages SET entry = $1 WHERE sha = $2", json, entry.Sha256);
        }
    }

    /// <summary>Tutti i messaggi dell'archivio (uno per contenuto), opzionalmente filtrati sul testo completo.</summary>
    public List<SnapshotEntry> SearchAll(string text = "", int limit = 5000)
    {
        if (_search is null) return [];
        var q = text.Trim();
        var rows = q.Length == 0
            ? _search.Query("SELECT entry FROM messages ORDER BY date DESC LIMIT $1", limit)
            : _search.Query("SELECT entry FROM messages WHERE subject LIKE $1 OR sender LIKE $1 OR recipients LIKE $1 OR body LIKE $1 ORDER BY date DESC LIMIT $2",
                            "%" + q.Replace("%", "") + "%", limit);
        return rows.Select(r => { try { return ArchiveJson.Read<SnapshotEntry>(r.S("entry")); } catch { return null; } }).OfType<SnapshotEntry>().ToList();
    }

    public int UniqueCount() => _search?.Query("SELECT COUNT(*) AS n FROM messages").FirstOrDefault()?.I("n") ?? 0;

    /// <summary>Indicizza i messaggi che ancora non lo sono (archivio appena collegato o creato da un'altra installazione).</summary>
    public int RebuildIndex()
    {
        var known = IndexedShas();
        var added = 0;
        foreach (var info in Snapshots())
        {
            Snapshot snapshot;
            try { snapshot = Load(info.Id); } catch { continue; }
            foreach (var e in snapshot.Entries)
            {
                if (known.Contains(e.Sha256) || !File.Exists(ObjectPath(e.Sha256))) continue;
                Index(e, new ParsedMessage(File.ReadAllBytes(ObjectPath(e.Sha256))));
                known.Add(e.Sha256);
                added++;
            }
        }
        return added;
    }

    /// <summary>Controlla ogni file dell'archivio e ripara l'indice di ricerca.</summary>
    public ArchiveReport Verify()
    {
        var report = new ArchiveReport();
        var present = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "objects"), "*.eml", SearchOption.AllDirectories))
        {
            var sha = Path.GetFileNameWithoutExtension(file);
            byte[] data;
            try { data = File.ReadAllBytes(file); } catch { report.Corrupted.Add(sha); continue; }
            report.Objects++;
            report.Bytes += data.Length;
            if (Sha256(data) == sha) present.Add(sha); else report.Corrupted.Add(sha);
        }
        var referenced = new HashSet<string>();
        var infos = Snapshots();
        report.Snapshots = infos.Count;
        foreach (var info in infos)
            try { foreach (var e in Load(info.Id).Entries) referenced.Add(e.Sha256); } catch { }
        report.Missing = referenced.Except(present).Count();
        report.Reindexed = RebuildIndex();
        return report;
    }

    public long DiskUsage() =>
        Directory.EnumerateFiles(Path.Combine(Root, "objects"), "*.eml", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    // MARK: Export e import

    internal static string SafeName(string s)
    {
        var cleaned = new string(s.Select(c => "/\\:*?\"<>|\n\r\t".Contains(c) ? ' ' : c).ToArray()).Trim();
        if (cleaned.Length == 0) return "senza oggetto";
        return cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }

    /// <summary>Scrive ogni messaggio come file .eml, in sottocartelle account/cartella.</summary>
    public int ExportEml(IEnumerable<SnapshotEntry> entries, string directory)
    {
        var written = 0;
        foreach (var e in entries)
        {
            var dir = Path.Combine(directory, SafeName(e.AccountEmail), SafeName(e.FolderName));
            Directory.CreateDirectory(dir);
            var name = $"{e.Date.ToLocalTime():yyyy-MM-dd HHmm} {SafeName(e.Subject)} [{e.Sha256[..6]}].eml";
            File.WriteAllBytes(Path.Combine(dir, name), Data(e.Sha256));
            written++;
        }
        return written;
    }

    public void ExportMbox(IEnumerable<SnapshotEntry> entries, string file)
    {
        using var output = File.Create(file);
        foreach (var e in entries)
        {
            var raw = Data(e.Sha256);
            var header = $"From {(e.FromEmail.Length == 0 ? "MAILER-DAEMON" : e.FromEmail)} {e.Date.ToUniversalTime().ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}\n";
            output.Write(Encoding.ASCII.GetBytes(header));
            var lines = SplitLines(raw);
            if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            foreach (var line in lines)
            {
                var probe = 0;
                while (probe < line.Length && line[probe] == (byte)'>') probe++;
                if (StartsWithFrom(line, probe)) output.WriteByte((byte)'>');
                output.Write(line);
                output.WriteByte((byte)'\n');
            }
            output.WriteByte((byte)'\n');
        }
    }

    private static readonly byte[] FromMarker = "From "u8.ToArray();

    private static bool StartsWithFrom(byte[] line, int offset) =>
        line.Length - offset >= FromMarker.Length && line.AsSpan(offset, FromMarker.Length).SequenceEqual(FromMarker);

    /// <summary>Righe di un file, senza i caratteri di fine riga.</summary>
    private static List<byte[]> SplitLines(byte[] data)
    {
        var lines = new List<byte[]>();
        var start = 0;
        for (var i = 0; i <= data.Length; i++)
        {
            if (i < data.Length && data[i] != (byte)'\n') continue;
            var end = i;
            if (end > start && data[end - 1] == (byte)'\r') end--;
            lines.Add(data[start..end]);
            start = i + 1;
        }
        return lines;
    }

    public static List<byte[]> SplitMbox(byte[] data)
    {
        var messages = new List<byte[]>();
        MemoryStream? current = null;
        void Finish()
        {
            if (current is null || current.Length == 0) return;
            var bytes = current.ToArray();
            // Ogni messaggio è seguito da una riga vuota di separazione: va tolta.
            if (bytes.Length >= 4 && bytes[^4] == 13 && bytes[^3] == 10 && bytes[^2] == 13 && bytes[^1] == 10) bytes = bytes[..^2];
            messages.Add(bytes);
        }
        var lines = SplitLines(data);
        // L'ultima riga vuota del file deriva dal fine riga finale: non fa parte del messaggio.
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        foreach (var line in lines)
        {
            if (StartsWithFrom(line, 0)) { Finish(); current = new MemoryStream(); continue; }
            if (current is null) continue;
            var probe = 0;
            while (probe < line.Length && line[probe] == (byte)'>') probe++;
            current.Write(probe > 0 && StartsWithFrom(line, probe) ? line.AsSpan(1) : line);
            current.Write("\r\n"u8);
        }
        Finish();
        return messages;
    }

    internal static string NewId(DateTime date) =>
        date.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4];

    /// <summary>Porta in questo archivio gli snapshot di un altro archivio Inbooox (un altro disco, un altro computer, la versione Mac).
    /// Ogni messaggio viene verificato prima di essere copiato; gli snapshot già presenti vengono saltati.</summary>
    public (int Snapshots, int NewObjects, int Skipped) ImportArchive(BackupRepository other, Action<int, int>? progress = null)
    {
        if (other.Manifest.Id == Manifest.Id && Path.GetFullPath(other.Root).TrimEnd(Path.DirectorySeparatorChar) == Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar))
            throw new MailException("È lo stesso archivio che stai già usando.");
        var existing = Snapshots().Select(s => s.Id).ToHashSet();
        var incoming = other.Snapshots().Where(s => !existing.Contains(s.Id)).ToList();
        int copied = 0, newObjects = 0, failed = 0;
        for (var i = 0; i < incoming.Count; i++)
        {
            progress?.Invoke(i, incoming.Count);
            var info = incoming[i];
            var snapshot = other.Load(info.Id);
            var kept = new List<SnapshotEntry>();
            foreach (var e in snapshot.Entries)
            {
                if (Has(e.Sha256)) { kept.Add(e); continue; }
                byte[] raw;
                try { raw = other.Data(e.Sha256); } catch { failed++; continue; }
                if (Store(raw).IsNew) newObjects++;
                Index(e, new ParsedMessage(raw));
                kept.Add(e);
            }
            snapshot.Entries = kept;
            snapshot.Info.MessageCount = kept.Count;
            snapshot.Info.ImportedFrom ??= other.Manifest.Name;
            if (kept.Count < info.MessageCount) snapshot.Info.Warnings.Add($"{info.MessageCount - kept.Count} messaggi danneggiati nell'archivio di origine non sono stati copiati.");
            Save(snapshot);
            copied++;
        }
        progress?.Invoke(incoming.Count, incoming.Count);
        return (copied, newObjects, failed);
    }

    /// <summary>Porta vecchia posta (file .eml o .mbox) dentro l'archivio come snapshot a sé.</summary>
    public SnapshotInfo ImportMessages(IEnumerable<byte[]> raws, string label, string note)
    {
        var entries = new List<SnapshotEntry>();
        int newObjects = 0; long bytesAdded = 0, total = 0;
        foreach (var raw in raws.Where(r => r.Length > 0))
        {
            var (sha, isNew) = Store(raw);
            if (isNew) { newObjects++; bytesAdded += raw.Length; }
            total += raw.Length;
            var p = new ParsedMessage(raw);
            var entry = new SnapshotEntry
            {
                AccountId = "import", AccountEmail = "Importati", AccountName = "Importati", FolderPath = label, FolderName = label,
                FolderRole = FolderRole.Other, RemoteKey = "import|" + sha, MessageId = p.MessageId, Subject = p.Subject,
                FromName = p.From.Name, FromEmail = p.From.Email, Date = p.Date ?? DateTime.UtcNow, Flags = MailFlags.Seen,
                Size = raw.Length, Sha256 = sha, HasAttachments = p.HasRealAttachments,
            };
            entries.Add(entry);
            Index(entry, p);
        }
        var now = DateTime.UtcNow;
        var info = new SnapshotInfo
        {
            Id = NewId(now), CreatedAt = now, Note = note, MessageCount = entries.Count, NewObjects = newObjects, BytesAdded = bytesAdded,
            TotalBytes = total, Accounts = ["Importati"], FolderCount = 1, IsImport = true, Summary = "Importazione da file",
        };
        Save(new Snapshot { Info = info, Options = new BackupOptions { Note = note }, Entries = entries });
        return info;
    }
}

// MARK: - Backup

public sealed record BackupProgress(string Folder, int Done, int Total, int Downloaded, int Failed);

public sealed record BackupSource(IMailProvider Provider, IReadOnlyList<Folder> Folders);

public static class BackupEngine
{
    internal static string Describe(BackupOptions o)
    {
        var it = CultureInfo.GetCultureInfo("it-IT");
        var bits = new List<string>();
        if (o.Since is { } s) bits.Add($"dal {s.ToLocalTime().ToString("d MMM yyyy", it)}");
        if (o.Before is { } b) bits.Add($"fino al {b.ToLocalTime().ToString("d MMM yyyy", it)}");
        if (o.OnlyFlagged) bits.Add("solo speciali");
        if (o.OnlyUnread) bits.Add("solo non letti");
        if (o.MaxSizeMb is { } m) bits.Add($"max {m} MB per messaggio");
        return bits.Count == 0 ? "Tutti i messaggi delle cartelle scelte" : string.Join(", ", bits);
    }

    /// <summary>Crea uno snapshot: scarica solo i messaggi non ancora presenti nell'archivio.</summary>
    public static async Task<SnapshotInfo> RunAsync(BackupRepository repo, IReadOnlyList<BackupSource> sources, BackupOptions options,
                                                    Action<BackupProgress> progress, bool automatic = false, bool archival = false,
                                                    CancellationToken ct = default)
    {
        var index = repo.LoadIndex();
        var searchable = repo.IndexedShas();
        var entries = new List<SnapshotEntry>();
        var warnings = new List<string>();
        int newObjects = 0, skipped = 0, failed = 0, folderCount = 0;
        long bytesAdded = 0, totalBytes = 0;
        var query = new FetchQuery(Since: options.Since, Before: options.Before, FlaggedOnly: options.OnlyFlagged, UnreadOnly: options.OnlyUnread);
        long? sizeLimit = options.MaxSizeMb is { } mb ? mb * 1_048_576L : null;
        try
        {
            foreach (var source in sources)
            {
                var account = source.Provider.Account;
                foreach (var folder in source.Folders)
                {
                    ct.ThrowIfCancellationRequested();
                    var label = $"{account.Name} › {folder.Name}";
                    progress(new BackupProgress(label, 0, 0, newObjects, failed));
                    IReadOnlyList<MessageRef> refs;
                    IReadOnlyDictionary<string, MessageState> states;
                    try
                    {
                        refs = await source.Provider.ListRefsAsync(folder, query, ct);
                        states = await source.Provider.FetchStatesAsync(folder, refs.Select(r => r.RemoteId).ToList(), ct);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception e) { warnings.Add($"{label}: {e.Message}"); continue; }
                    folderCount++;
                    for (var n = 0; n < refs.Count; n++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var r = refs[n];
                        var state = states.GetValueOrDefault(r.RemoteId) ?? new MessageState(MailFlags.None, 0);
                        if (sizeLimit is { } limit && state.Size > limit) { skipped++; continue; }
                        index.TryGetValue(r.RemoteKey, out var record);
                        ParsedMessage? parsedNow = null;
                        if (record is null || !repo.Has(record.Sha))
                        {
                            try
                            {
                                var raw = await source.Provider.FetchRawAsync(folder, r.RemoteId, ct);
                                var (sha, isNew) = repo.Store(raw);
                                if (isNew) { newObjects++; bytesAdded += raw.Length; }
                                var p = new ParsedMessage(raw);
                                parsedNow = p;
                                record = new IndexRecord
                                {
                                    Sha = sha, MessageId = p.MessageId, Subject = p.Subject, FromName = p.From.Name, FromEmail = p.From.Email,
                                    Date = p.Date ?? DateTime.UtcNow, Size = raw.Length, HasAttachments = p.HasRealAttachments,
                                };
                                index[r.RemoteKey] = record;
                                if (newObjects % 200 == 0) repo.SaveIndex(index);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception e)
                            {
                                failed++;
                                if (warnings.Count < 20) warnings.Add($"{folder.Name}: {e.Message}");
                                continue;
                            }
                        }
                        totalBytes += record.Size;
                        var entry = new SnapshotEntry
                        {
                            AccountId = account.Id, AccountEmail = account.Email, AccountName = account.Name, FolderPath = folder.Path,
                            FolderName = folder.Name, FolderRole = folder.Role, RemoteKey = r.RemoteKey, MessageId = record.MessageId,
                            Subject = record.Subject, FromName = record.FromName, FromEmail = record.FromEmail, Date = record.Date,
                            Flags = state.Flags, Size = record.Size, Sha256 = record.Sha, HasAttachments = record.HasAttachments, RemoteId = r.RemoteId,
                        };
                        entries.Add(entry);
                        if (parsedNow is null && !searchable.Contains(record.Sha) && repo.Has(record.Sha)) parsedNow = new ParsedMessage(repo.Data(record.Sha));
                        repo.Index(entry, parsedNow);
                        searchable.Add(record.Sha);
                        if (n % 5 == 0 || n == refs.Count - 1) progress(new BackupProgress(label, n + 1, refs.Count, newObjects, failed));
                    }
                }
            }
        }
        finally { repo.SaveIndex(index); }
        if (entries.Count == 0 && warnings.Count > 0) throw new MailException("Backup non riuscito: " + warnings[0]);
        var now = DateTime.UtcNow;
        var info = new SnapshotInfo
        {
            Id = BackupRepository.NewId(now), CreatedAt = now, Note = options.Note, MessageCount = entries.Count, NewObjects = newObjects,
            BytesAdded = bytesAdded, TotalBytes = totalBytes, Accounts = sources.Select(s => s.Provider.Account.Name).ToList(),
            FolderCount = folderCount, Skipped = skipped, Failed = failed, Warnings = warnings, Summary = Describe(options),
            IsAutomatic = automatic ? true : null, IsArchival = archival ? true : null,
        };
        repo.Save(new Snapshot { Info = info, Options = options, Entries = entries });
        return info;
    }
}

// MARK: - Archiviazione della posta vecchia

public static class ArchiveEngine
{
    /// <summary>
    /// Salva nell'archivio la posta precedente a <paramref name="before"/>. Il server non viene mai toccato:
    /// i messaggi restano anche lì, così esiste sempre una doppia copia.
    /// </summary>
    public static Task<SnapshotInfo> ArchiveAsync(BackupRepository repo, IReadOnlyList<BackupSource> sources, DateTime before,
                                                  string note, Action<BackupProgress> progress, CancellationToken ct = default)
    {
        var safe = sources.Select(s => new BackupSource(s.Provider,
            s.Folders.Where(f => f.Role is not (FolderRole.Trash or FolderRole.Spam or FolderRole.Drafts)).ToList())).ToList();
        return BackupEngine.RunAsync(repo, safe, new BackupOptions { Before = before, Note = note }, progress, archival: true, ct: ct);
    }
}

// MARK: - Restore

public sealed class RestoreReport
{
    public int Restored { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; } = [];
}

public static class RestoreEngine
{
    /// <summary>Dove rimettere un messaggio: stessa cartella, poi stesso ruolo, poi stesso nome; se manca, la crea.</summary>
    internal static async Task<Folder> DestinationAsync(SnapshotEntry entry, IMailProvider provider, List<Folder> folders, CancellationToken ct)
    {
        var sameAccount = provider.Account.Email.Equals(entry.AccountEmail, StringComparison.OrdinalIgnoreCase);
        if (sameAccount && folders.FirstOrDefault(f => f.Path == entry.FolderPath) is { } same) return same;
        if (entry.FolderRole != FolderRole.Other && folders.FirstOrDefault(f => f.Role == entry.FolderRole) is { } byRole) return byRole;
        if (folders.FirstOrDefault(f => f.Name.Equals(entry.FolderName, StringComparison.OrdinalIgnoreCase)) is { } byName) return byName;
        var created = await provider.CreateFolderAsync(entry.FolderName, ct);
        folders.Add(created);
        return created;
    }

    /// <summary>Ripristina i messaggi scelti su un account.</summary>
    /// <param name="targetFolder">Se indicata, tutto finisce lì; altrimenti ogni messaggio torna nella cartella che aveva.</param>
    /// <param name="skipExisting">Non ricarica i messaggi che sul server ci sono già (confronto per Message-ID).</param>
    public static async Task<RestoreReport> RestoreAsync(BackupRepository repo, IReadOnlyList<SnapshotEntry> entries, IMailProvider provider,
                                                         Folder? targetFolder, bool skipExisting, Action<int, int> progress, CancellationToken ct = default)
    {
        var report = new RestoreReport();
        var folders = (await provider.ListFoldersAsync(ct)).ToList();
        var groups = new Dictionary<string, (Folder Folder, List<SnapshotEntry> Entries)>();
        foreach (var e in entries)
        {
            var dest = targetFolder ?? await DestinationAsync(e, provider, folders, ct);
            if (!groups.TryGetValue(dest.Id, out var g)) groups[dest.Id] = g = (dest, []);
            g.Entries.Add(e);
        }
        var done = 0;
        foreach (var (folder, list) in groups.Values.OrderBy(g => g.Folder.Name))
        {
            var existing = skipExisting
                ? await provider.ExistingMessageIdsAsync(folder, list.Select(e => e.MessageId).Where(m => m.Length > 0).ToHashSet(), ct)
                : new HashSet<string>();
            foreach (var e in list)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                if (e.MessageId.Length > 0 && existing.Contains(e.MessageId)) report.Skipped++;
                else
                {
                    try
                    {
                        await provider.AppendAsync(repo.Data(e.Sha256), folder, e.Flags & ~MailFlags.Deleted, e.Date, ct);
                        report.Restored++;
                        if (e.MessageId.Length > 0) existing.Add(e.MessageId);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        report.Failed++;
                        if (report.Errors.Count < 10) report.Errors.Add($"{e.Subject}: {ex.Message}");
                    }
                }
                progress(done, entries.Count);
            }
        }
        return report;
    }
}
