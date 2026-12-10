using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace Inbooox.Core;

/// <summary>Account IMAP/SMTP generico (Gmail con password per le app, iCloud, Libero, Aruba…).</summary>
public sealed class ImapProvider(Account account, Func<string?> password) : IMailProvider, IDisposable
{
    public Account Account { get; } = account;
    private readonly ImapClient _client = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<Folder> _cachedFolders = [];

    private const MessageSummaryItems SummaryItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate |
        MessageSummaryItems.Size | MessageSummaryItems.Envelope;

    private static readonly HeaderId[] SummaryHeaders =
        [HeaderId.MessageId, HeaderId.ContentType, HeaderId.ListUnsubscribe, HeaderId.ListId, HeaderId.Precedence];

    private static SecureSocketOptions Socket(ConnectionSecurity s) => s switch
    {
        ConnectionSecurity.Tls => SecureSocketOptions.SslOnConnect,
        ConnectionSecurity.StartTls => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.None,
    };

    public void Dispose()
    {
        try { if (_client.IsConnected) _client.Disconnect(true); } catch { }
        _client.Dispose();
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_client.IsConnected && _client.IsAuthenticated) return;
        var pw = password();
        if (string.IsNullOrEmpty(pw))
            throw new MailException($"Password mancante per {Account.LoginName}. Inseriscila in Impostazioni › Account.");
        if (!_client.IsConnected) await _client.ConnectAsync(Account.ImapHost, Account.ImapPort, Socket(Account.ImapSecurity), ct);
        try { await _client.AuthenticateAsync(Account.LoginName, pw, ct); }
        catch (AuthenticationException e) { throw new MailException($"Accesso IMAP rifiutato da {Account.ImapHost}: {e.Message}"); }
    }

    /// <summary>Esegue un'operazione con la connessione aperta, una alla volta; riprova una volta se la connessione è caduta.</summary>
    private async Task<T> PerformAsync<T>(Func<Task<T>> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EnsureConnectedAsync(ct);
            try { return await body(); }
            catch (Exception e) when (e is IOException or ServiceNotConnectedException or ImapProtocolException)
            {
                try { await _client.DisconnectAsync(false, ct); } catch { }
                await EnsureConnectedAsync(ct);
                return await body();
            }
        }
        finally { _gate.Release(); }
    }

    private Task PerformAsync(Func<Task> body, CancellationToken ct) => PerformAsync(async () => { await body(); return true; }, ct);

    private async Task<IMailFolder> OpenAsync(string path, CancellationToken ct)
    {
        var f = await _client.GetFolderAsync(path, ct);
        if (!f.IsOpen || f.Access != FolderAccess.ReadWrite) await f.OpenAsync(FolderAccess.ReadWrite, ct);
        return f;
    }

    // MARK: Cartelle

    internal static FolderRole RoleOf(string path, FolderAttributes attributes)
    {
        if (path.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) return FolderRole.Inbox;
        if (attributes.HasFlag(FolderAttributes.Sent)) return FolderRole.Sent;
        if (attributes.HasFlag(FolderAttributes.Drafts)) return FolderRole.Drafts;
        if (attributes.HasFlag(FolderAttributes.Trash)) return FolderRole.Trash;
        if (attributes.HasFlag(FolderAttributes.Junk)) return FolderRole.Spam;
        if (attributes.HasFlag(FolderAttributes.Archive) || attributes.HasFlag(FolderAttributes.All)) return FolderRole.Archive;
        if (attributes.HasFlag(FolderAttributes.Flagged)) return FolderRole.Starred;
        var last = path.ToLowerInvariant().Split('/', '.').Last();
        return last switch
        {
            "sent" or "sent items" or "sent messages" or "inviata" or "posta inviata" or "inviati" => FolderRole.Sent,
            "drafts" or "bozze" or "draft" => FolderRole.Drafts,
            "trash" or "cestino" or "deleted items" or "deleted messages" or "posta eliminata" => FolderRole.Trash,
            "spam" or "junk" or "junk e-mail" or "posta indesiderata" or "indesiderata" => FolderRole.Spam,
            "archive" or "archivio" or "archives" => FolderRole.Archive,
            _ => FolderRole.Other,
        };
    }

    public Task<IReadOnlyList<Folder>> ListFoldersAsync(CancellationToken ct = default) => PerformAsync<IReadOnlyList<Folder>>(async () =>
    {
        var all = new List<IMailFolder> { _client.Inbox };
        foreach (var ns in _client.PersonalNamespaces)
            all.AddRange(await _client.GetFoldersAsync(ns, StatusItems.None, false, ct));
        var result = new List<Folder>();
        foreach (var f in all.DistinctBy(f => f.FullName))
        {
            if (f.Attributes.HasFlag(FolderAttributes.NoSelect) || f.Attributes.HasFlag(FolderAttributes.NonExistent)) continue;
            int unread = 0, total = 0;
            try { await f.StatusAsync(StatusItems.Count | StatusItems.Unread, ct); unread = f.Unread; total = f.Count; } catch { }
            var role = RoleOf(f.FullName, f.Attributes);
            result.Add(new Folder(Account.Id, f.FullName, role == FolderRole.Inbox ? "Posta in arrivo" : f.Name, role, unread, total));
        }
        // Un solo ruolo "speciale" per account: i doppioni tornano cartelle normali.
        var seen = new HashSet<FolderRole>();
        for (var i = 0; i < result.Count; i++)
            if (result[i].Role != FolderRole.Other && !seen.Add(result[i].Role)) result[i] = result[i].With(FolderRole.Other);
        result = result.OrderBy(f => (int)f.Role).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _cachedFolders = result;
        return result;
    }, ct);

    private async Task<Folder?> FolderWithRoleAsync(FolderRole role, CancellationToken ct)
    {
        if (_cachedFolders.Count == 0) await ListFoldersAsync(ct);
        return _cachedFolders.FirstOrDefault(f => f.Role == role);
    }

    // MARK: Lettura

    internal static SearchQuery Criteria(FetchQuery q)
    {
        SearchQuery query = SearchQuery.All;
        if (q.Since is { } s) query = query.And(SearchQuery.DeliveredAfter(s.Date));
        if (q.Before is { } b) query = query.And(SearchQuery.DeliveredBefore(b.Date));
        if (q.FlaggedOnly) query = query.And(SearchQuery.Flagged);
        if (q.UnreadOnly) query = query.And(SearchQuery.NotSeen);
        return query;
    }

    internal static MailFlags FromImap(MessageFlags? flags)
    {
        var f = MailFlags.None;
        if (flags is not { } v) return f;
        if (v.HasFlag(MessageFlags.Seen)) f |= MailFlags.Seen;
        if (v.HasFlag(MessageFlags.Flagged)) f |= MailFlags.Flagged;
        if (v.HasFlag(MessageFlags.Answered)) f |= MailFlags.Answered;
        if (v.HasFlag(MessageFlags.Draft)) f |= MailFlags.Draft;
        if (v.HasFlag(MessageFlags.Deleted)) f |= MailFlags.Deleted;
        return f;
    }

    internal static MessageFlags ToImap(MailFlags f)
    {
        var v = MessageFlags.None;
        if (f.HasFlag(MailFlags.Seen)) v |= MessageFlags.Seen;
        if (f.HasFlag(MailFlags.Flagged)) v |= MessageFlags.Flagged;
        if (f.HasFlag(MailFlags.Answered)) v |= MessageFlags.Answered;
        if (f.HasFlag(MailFlags.Draft)) v |= MessageFlags.Draft;
        return v;
    }

    private string Key(Folder folder, uint validity, UniqueId uid) => $"imap|{Account.Email}|{folder.Path}|{validity}|{uid.Id}";

    private static List<UniqueId> Uids(IEnumerable<string> ids) =>
        ids.Select(i => uint.TryParse(i, out var v) ? new UniqueId(v) : UniqueId.Invalid).Where(u => u.IsValid).ToList();

    private async Task<(IMailFolder Folder, List<UniqueId> Uids)> SearchAsync(Folder folder, FetchQuery query, CancellationToken ct)
    {
        var f = await OpenAsync(folder.Path, ct);
        var uids = (await f.SearchAsync(Criteria(query), ct)).OrderBy(u => u.Id).ToList();
        if (query.Limit is { } limit && uids.Count > limit) uids = uids.Skip(uids.Count - limit).ToList();
        return (f, uids);
    }

    public Task<IReadOnlyList<MailSummary>> FetchSummariesAsync(Folder folder, FetchQuery query, CancellationToken ct = default) =>
        PerformAsync<IReadOnlyList<MailSummary>>(async () =>
        {
            var (f, uids) = await SearchAsync(folder, query, ct);
            var result = new List<MailSummary>();
            foreach (var chunk in uids.Chunked(250))
            {
                var request = new FetchRequest(SummaryItems) { Headers = new HeaderSet(SummaryHeaders) };
                foreach (var s in await f.FetchAsync(chunk, request, ct))
                {
                    var env = s.Envelope;
                    var headers = s.Headers ?? [];
                    result.Add(new MailSummary
                    {
                        AccountId = Account.Id, FolderId = folder.Id, RemoteId = s.UniqueId.Id.ToString(),
                        RemoteKey = Key(folder, f.UidValidity, s.UniqueId),
                        MessageId = (headers["Message-ID"] ?? "").Trim(),
                        Subject = env?.Subject ?? "",
                        From = env?.From.Mailboxes.Select(MimeHelpers.ToAddress).FirstOrDefault() ?? new EmailAddress(""),
                        To = MimeHelpers.ToAddresses(env?.To), Cc = MimeHelpers.ToAddresses(env?.Cc),
                        Date = (env?.Date ?? s.InternalDate ?? DateTimeOffset.Now).UtcDateTime,
                        Flags = FromImap(s.Flags),
                        HasAttachments = (headers["Content-Type"] ?? "").Trim().StartsWith("multipart/mixed", StringComparison.OrdinalIgnoreCase),
                        Size = (int)(s.Size ?? 0),
                        IsBulk = MimeHelpers.LooksBulk(headers),
                    });
                }
            }
            return result.OrderByDescending(m => m.Date).ToList();
        }, ct);

    public Task<IReadOnlyList<MessageRef>> ListRefsAsync(Folder folder, FetchQuery query, CancellationToken ct = default) =>
        PerformAsync<IReadOnlyList<MessageRef>>(async () =>
        {
            var (f, uids) = await SearchAsync(folder, query, ct);
            return uids.Select(u => new MessageRef(u.Id.ToString(), Key(folder, f.UidValidity, u))).ToList();
        }, ct);

    public Task<IReadOnlyDictionary<string, MessageState>> FetchStatesAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default) =>
        PerformAsync<IReadOnlyDictionary<string, MessageState>>(async () =>
        {
            var f = await OpenAsync(folder.Path, ct);
            var result = new Dictionary<string, MessageState>();
            foreach (var chunk in Uids(remoteIds).Chunked(250))
                foreach (var s in await f.FetchAsync(chunk, new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.Size), ct))
                    result[s.UniqueId.Id.ToString()] = new MessageState(FromImap(s.Flags), (int)(s.Size ?? 0));
            return result;
        }, ct);

    public Task<byte[]> FetchRawAsync(Folder folder, string remoteId, CancellationToken ct = default) => PerformAsync(async () =>
    {
        var f = await OpenAsync(folder.Path, ct);
        var uid = Uids([remoteId]).FirstOrDefault();
        if (!uid.IsValid) throw new MailException("Il messaggio non è più sul server.");
        using var stream = await f.GetStreamAsync(uid, string.Empty, ct);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        return ms.ToArray();
    }, ct);

    public Task<ISet<string>> ExistingMessageIdsAsync(Folder folder, ISet<string> among, CancellationToken ct = default) =>
        PerformAsync<ISet<string>>(async () =>
        {
            var present = new HashSet<string>();
            if (among.Count == 0) return present;
            var f = await OpenAsync(folder.Path, ct);
            var uids = await f.SearchAsync(SearchQuery.All, ct);
            foreach (var chunk in uids.Chunked(500))
                foreach (var s in await f.FetchAsync(chunk, new FetchRequest(MessageSummaryItems.UniqueId) { Headers = new HeaderSet([HeaderId.MessageId]) }, ct))
                {
                    var id = (s.Headers?["Message-ID"] ?? "").Trim();
                    if (among.Contains(id)) present.Add(id);
                }
            return present;
        }, ct);

    // MARK: Modifiche

    public Task SetFlagsAsync(Folder folder, IReadOnlyList<string> remoteIds, MailFlags add, MailFlags remove, CancellationToken ct = default) =>
        PerformAsync(async () =>
        {
            var f = await OpenAsync(folder.Path, ct);
            var uids = Uids(remoteIds);
            if (uids.Count == 0) return;
            if (ToImap(add) != MessageFlags.None) await f.AddFlagsAsync(uids, ToImap(add), true, ct);
            if (ToImap(remove) != MessageFlags.None) await f.RemoveFlagsAsync(uids, ToImap(remove), true, ct);
        }, ct);

    public Task MoveAsync(Folder folder, IReadOnlyList<string> remoteIds, Folder to, CancellationToken ct = default) =>
        PerformAsync(async () =>
        {
            var uids = Uids(remoteIds);
            if (uids.Count == 0) return;
            var f = await OpenAsync(folder.Path, ct);
            var destination = await _client.GetFolderAsync(to.Path, ct);
            await f.MoveToAsync(uids, destination, ct);
        }, ct);

    private Task DeleteForeverAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct) =>
        PerformAsync(async () =>
        {
            var uids = Uids(remoteIds);
            if (uids.Count == 0) return;
            var f = await OpenAsync(folder.Path, ct);
            await f.AddFlagsAsync(uids, MessageFlags.Deleted, true, ct);
            if (_client.Capabilities.HasFlag(ImapCapabilities.UidPlus)) await f.ExpungeAsync(uids, ct);
            else await f.ExpungeAsync(ct);
        }, ct);

    public async Task TrashAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default)
    {
        if (folder.Role == FolderRole.Trash) { await DeleteForeverAsync(folder, remoteIds, ct); return; }
        var trash = await FolderWithRoleAsync(FolderRole.Trash, ct);
        if (trash is null)
        {
            // L'account non ha un cestino: lo creo, così "elimina" non è mai definitivo per sbaglio.
            await CreateFolderAsync("Trash", ct);
            trash = (await ListFoldersAsync(ct)).FirstOrDefault(f => f.Role == FolderRole.Trash)
                    ?? throw new MailException("Impossibile creare la cartella Cestino su questo account.");
        }
        await MoveAsync(folder, remoteIds, trash, ct);
    }

    public async Task ArchiveAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default)
    {
        var archive = await FolderWithRoleAsync(FolderRole.Archive, ct);
        if (archive is null)
        {
            archive = await CreateFolderAsync("Archive", ct);
            await ListFoldersAsync(ct);
        }
        await MoveAsync(folder, remoteIds, archive, ct);
    }

    public Task AppendAsync(byte[] raw, Folder to, MailFlags flags, DateTime? date, CancellationToken ct = default) =>
        PerformAsync(async () =>
        {
            var f = await _client.GetFolderAsync(to.Path, ct);
            var message = MimeMessage.Load(new MemoryStream(raw));
            var request = new AppendRequest(message, ToImap(flags));
            if (date is { } d) request.InternalDate = new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc));
            await f.AppendAsync(request, ct);
        }, ct);

    public Task<Folder> CreateFolderAsync(string name, CancellationToken ct = default) => PerformAsync(async () =>
    {
        var root = _client.PersonalNamespaces.Count > 0 ? await _client.GetFolderAsync(_client.PersonalNamespaces[0].Path, ct) : _client.Inbox;
        var created = await root.CreateAsync(name, true, ct) ?? throw new MailException("Il server non ha creato la cartella.");
        return new Folder(Account.Id, created.FullName, name, RoleOf(created.FullName, created.Attributes));
    }, ct);

    /// <summary>Client SMTP che chiede le notifiche di consegna (DSN, RFC 3461) quando richiesto.</summary>
    private sealed class DsnSmtpClient : SmtpClient
    {
        public bool WantDsn { get; set; }
        protected override DeliveryStatusNotification? GetDeliveryStatusNotifications(MimeMessage message, MailboxAddress mailbox) =>
            WantDsn ? DeliveryStatusNotification.Success | DeliveryStatusNotification.Failure | DeliveryStatusNotification.Delay : null;
    }

    public async Task<bool> SendAsync(byte[] raw, string from, IReadOnlyList<string> recipients, bool deliveryReceipt, CancellationToken ct = default)
    {
        if (recipients.Count == 0) throw new MailException("Nessun destinatario.");
        var pw = password();
        if (string.IsNullOrEmpty(pw)) throw new MailException($"Password mancante per {Account.Email}.");
        var message = MimeMessage.Load(new MemoryStream(raw));
        using var smtp = new DsnSmtpClient();
        await smtp.ConnectAsync(Account.SmtpHost, Account.SmtpPort, Socket(Account.SmtpSecurity), ct);
        try { await smtp.AuthenticateAsync(Account.LoginName, pw, ct); }
        catch (AuthenticationException e) { throw new MailException($"Il server SMTP ha rifiutato l'accesso: {e.Message}"); }
        var dsn = deliveryReceipt && smtp.Capabilities.HasFlag(SmtpCapabilities.Dsn);
        smtp.WantDsn = dsn;
        await smtp.SendAsync(message, new MailboxAddress("", from), recipients.Select(r => new MailboxAddress("", r)), ct);
        await smtp.DisconnectAsync(true, ct);
        // Gmail salva da solo nella Posta inviata: con gli altri server la copia la mettiamo noi.
        if (!Account.ImapHost.Equals("imap.gmail.com", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (await FolderWithRoleAsync(FolderRole.Sent, ct) is { } sent) await AppendAsync(raw, sent, MailFlags.Seen, DateTime.UtcNow, ct);
            }
            catch { }
        }
        return dsn || !deliveryReceipt;
    }
}
