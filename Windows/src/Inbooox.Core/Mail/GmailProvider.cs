using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Inbooox.Core;

internal static class Base64Url
{
    public static string Encode(byte[] data) => Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static byte[] Decode(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        while (s.Length % 4 != 0) s += "=";
        return Convert.FromBase64String(s);
    }
}

/// <summary>Accesso Google per app desktop: PKCE + reindirizzamento su 127.0.0.1.</summary>
public static class GoogleOAuth
{
    /// <summary>Accesso completo alla posta: serve per poter eliminare definitivamente dal cestino.</summary>
    public const string Scope = "https://mail.google.com/";
    private static readonly Uri TokenUri = new("https://oauth2.googleapis.com/token");
    internal static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    internal static async Task<JsonObject> PostTokenAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        using var response = await Http.PostAsync(TokenUri, new FormUrlEncodedContent(fields), ct);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject ?? [];
        if (!response.IsSuccessStatusCode)
            throw new MailException("Google ha rifiutato l'accesso: " + ((string?)json["error_description"] ?? (string?)json["error"] ?? "errore sconosciuto"));
        return json;
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>Apre il browser, aspetta il consenso e restituisce il refresh token.</summary>
    public static async Task<string> AuthorizeAsync(string clientId, string clientSecret, string emailHint, Action<Uri> openBrowser, CancellationToken ct = default)
    {
        var verifier = Base64Url.Encode(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Guid.NewGuid().ToString();
        var port = FreePort();
        var redirect = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(redirect);
        listener.Start();

        var query = new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["redirect_uri"] = redirect, ["response_type"] = "code", ["scope"] = Scope,
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["access_type"] = "offline",
            ["prompt"] = "consent", ["state"] = state, ["login_hint"] = emailHint,
        };
        openBrowser(new Uri("https://accounts.google.com/o/oauth2/v2/auth?" +
                            string.Join("&", query.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)))));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        string? code = null;
        while (code is null)
        {
            var contextTask = listener.GetContextAsync();
            var finished = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(_ => { }));
            if (finished != contextTask) throw new MailException("Tempo scaduto in attesa dell'accesso Google.");
            var context = await contextTask;
            if (context.Request.Url?.AbsolutePath.StartsWith("/favicon") == true) { context.Response.Close(); continue; }
            var q = System.Web.HttpUtility.ParseQueryString(context.Request.Url?.Query ?? "");
            var ok = q["state"] == state && !string.IsNullOrEmpty(q["code"]);
            var html = $"<html><body style='font-family:Segoe UI,sans-serif;text-align:center;padding-top:80px'><h2>{(ok ? "Accesso completato" : "Accesso non riuscito")}</h2><p>Puoi chiudere questa scheda e tornare a Inbooox.</p></body></html>";
            var bytes = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.OutputStream.WriteAsync(bytes, ct);
            context.Response.Close();
            if (!ok) throw new MailException("Accesso Google annullato: " + (q["error"] ?? "nessun codice ricevuto"));
            code = q["code"];
        }
        listener.Stop();

        var fields = new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["code"] = code!, ["code_verifier"] = verifier,
            ["grant_type"] = "authorization_code", ["redirect_uri"] = redirect,
        };
        if (clientSecret.Length > 0) fields["client_secret"] = clientSecret;
        var json = await PostTokenAsync(fields, ct);
        return (string?)json["refresh_token"] ?? throw new MailException("Google non ha restituito un token di aggiornamento.");
    }
}

/// <summary>Account Gmail tramite le API di Google (etichette, ricerca, invio).</summary>
public sealed class GmailProvider(Account account, Func<(string? Refresh, string? Secret)> secrets) : IMailProvider
{
    public Account Account { get; } = account;
    private const string AllPath = "ALL";
    private static readonly Dictionary<string, (string Name, FolderRole Role)> SystemLabels = new()
    {
        ["INBOX"] = ("Posta in arrivo", FolderRole.Inbox), ["STARRED"] = ("Speciali", FolderRole.Starred), ["SENT"] = ("Inviata", FolderRole.Sent),
        ["DRAFT"] = ("Bozze", FolderRole.Drafts), ["SPAM"] = ("Spam", FolderRole.Spam), ["TRASH"] = ("Cestino", FolderRole.Trash),
    };
    private static readonly HashSet<string> BulkLabels = ["CATEGORY_PROMOTIONS", "CATEGORY_SOCIAL", "CATEGORY_UPDATES", "CATEGORY_FORUMS"];

    private string? _token;
    private DateTime _expiry = DateTime.MinValue;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        await _tokenGate.WaitAsync(ct);
        try
        {
            if (_token is not null && _expiry > DateTime.UtcNow.AddMinutes(1)) return _token;
            var (refresh, secret) = secrets();
            if (string.IsNullOrEmpty(refresh))
                throw new MailException("Account Gmail non collegato. Apri Impostazioni › Account e premi \"Collega a Google\".");
            var fields = new Dictionary<string, string> { ["client_id"] = Account.GmailClientId, ["refresh_token"] = refresh, ["grant_type"] = "refresh_token" };
            if (!string.IsNullOrEmpty(secret)) fields["client_secret"] = secret;
            var json = await GoogleOAuth.PostTokenAsync(fields, ct);
            _token = (string?)json["access_token"] ?? throw new MailException("Token Google non valido.");
            _expiry = DateTime.UtcNow.AddSeconds((int?)json["expires_in"] ?? 3000);
            return _token;
        }
        finally { _tokenGate.Release(); }
    }

    private async Task<JsonObject> ApiAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string>>? query = null,
                                            object? json = null, byte[]? rawBody = null, bool upload = false, CancellationToken ct = default)
    {
        var url = $"https://gmail.googleapis.com/{(upload ? "upload/" : "")}gmail/v1/users/me/{path}";
        if (query is not null)
        {
            var q = string.Join("&", query.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
            if (q.Length > 0) url += "?" + q;
        }
        var lastError = "errore sconosciuto";
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
            if (json is not null) request.Content = new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
            else if (rawBody is not null) { request.Content = new ByteArrayContent(rawBody); request.Content.Headers.ContentType = new MediaTypeHeaderValue("message/rfc822"); }
            using var response = await GoogleOAuth.Http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            var obj = (text.Length > 0 ? JsonNode.Parse(text) as JsonObject : null) ?? [];
            if (response.IsSuccessStatusCode) return obj;
            var status = (int)response.StatusCode;
            lastError = (string?)obj["error"]?["message"] ?? $"HTTP {status}";
            if (!(status == 429 || status >= 500 || (status == 403 && lastError.Contains("rate", StringComparison.OrdinalIgnoreCase)))) break;
            await Task.Delay(TimeSpan.FromMilliseconds(600 * Math.Pow(2, attempt)), ct);
        }
        throw new MailException("Gmail: " + lastError);
    }

    /// <summary>Esegue un'operazione per elemento con poche richieste in parallelo.</summary>
    private static async Task<List<T>> ParallelAsync<T>(IEnumerable<string> ids, Func<string, Task<T>> body, int width = 6)
    {
        var result = new List<T>();
        foreach (var chunk in ids.Chunked(width)) result.AddRange(await Task.WhenAll(chunk.Select(body)));
        return result;
    }

    // MARK: Cartelle

    public async Task<IReadOnlyList<Folder>> ListFoldersAsync(CancellationToken ct = default)
    {
        var labels = (await ApiAsync(HttpMethod.Get, "labels", ct: ct))["labels"]?.AsArray() ?? [];
        var shown = new List<(string Id, string Name, FolderRole Role)>();
        foreach (var l in labels)
        {
            var id = (string?)l?["id"]; var name = (string?)l?["name"];
            if (id is null || name is null) continue;
            if (SystemLabels.TryGetValue(id, out var sys)) shown.Add((id, sys.Name, sys.Role));
            else if ((string?)l?["type"] == "user") shown.Add((id, name, FolderRole.Other));
        }
        var counts = await ParallelAsync(shown.Select(s => s.Id), async id =>
        {
            var d = await ApiAsync(HttpMethod.Get, $"labels/{id}", ct: ct);
            return (Id: id, Unread: (int?)d["messagesUnread"] ?? 0, Total: (int?)d["messagesTotal"] ?? 0);
        });
        var byId = counts.ToDictionary(c => c.Id);
        var folders = shown.Select(s => new Folder(Account.Id, s.Id, s.Name, s.Role, byId[s.Id].Unread, byId[s.Id].Total)).ToList();
        folders.Add(new Folder(Account.Id, AllPath, "Tutti i messaggi", FolderRole.Archive));
        return folders.OrderBy(f => (int)f.Role).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // MARK: Lettura

    private async Task<List<string>> ListIdsAsync(Folder folder, FetchQuery query, CancellationToken ct)
    {
        var q = new List<string>();
        if (query.Since is { } s) q.Add($"after:{new DateTimeOffset(s).ToUnixTimeSeconds()}");
        if (query.Before is { } b) q.Add($"before:{new DateTimeOffset(b).ToUnixTimeSeconds()}");
        if (query.FlaggedOnly) q.Add("is:starred");
        if (query.UnreadOnly) q.Add("is:unread");
        var ids = new List<string>();
        string? pageToken = null;
        do
        {
            var items = new List<KeyValuePair<string, string>> { new("maxResults", Math.Min(500, query.Limit ?? 500).ToString()) };
            if (folder.Path != AllPath) items.Add(new("labelIds", folder.Path));
            if (folder.Role is FolderRole.Spam or FolderRole.Trash) items.Add(new("includeSpamTrash", "true"));
            if (q.Count > 0) items.Add(new("q", string.Join(' ', q)));
            if (pageToken is not null) items.Add(new("pageToken", pageToken));
            var page = await ApiAsync(HttpMethod.Get, "messages", items, ct: ct);
            ids.AddRange((page["messages"]?.AsArray() ?? []).Select(m => (string?)m?["id"]).OfType<string>());
            pageToken = (string?)page["nextPageToken"];
            if (query.Limit is { } limit && ids.Count >= limit) { ids = ids.Take(limit).ToList(); break; }
        } while (pageToken is not null);
        return ids;
    }

    private static MailFlags FlagsOf(IEnumerable<string> labels)
    {
        var set = labels.ToHashSet();
        var f = MailFlags.None;
        if (!set.Contains("UNREAD")) f |= MailFlags.Seen;
        if (set.Contains("STARRED")) f |= MailFlags.Flagged;
        if (set.Contains("DRAFT")) f |= MailFlags.Draft;
        return f;
    }

    private string Key(string id) => $"gmail|{Account.Email}|{id}";

    public async Task<IReadOnlyList<MailSummary>> FetchSummariesAsync(Folder folder, FetchQuery query, CancellationToken ct = default)
    {
        var ids = await ListIdsAsync(folder, query, ct);
        string[] wanted = ["From", "To", "Cc", "Subject", "Date", "Message-ID", "Content-Type", "List-Unsubscribe"];
        var list = await ParallelAsync(ids, async id =>
        {
            var items = new List<KeyValuePair<string, string>> { new("format", "metadata") };
            items.AddRange(wanted.Select(w => new KeyValuePair<string, string>("metadataHeaders", w)));
            var m = await ApiAsync(HttpMethod.Get, $"messages/{id}", items, ct: ct);
            var headers = new MimeKit.HeaderList();
            foreach (var h in m["payload"]?["headers"]?.AsArray() ?? [])
                try { headers.Add((string?)h?["name"] ?? "X-Unknown", (string?)h?["value"] ?? ""); } catch { }
            var labels = (m["labelIds"]?.AsArray() ?? []).Select(x => (string?)x).OfType<string>().ToList();
            var millis = long.TryParse((string?)m["internalDate"], out var ms) ? ms : 0;
            return new MailSummary
            {
                AccountId = Account.Id, FolderId = folder.Id, RemoteId = id, RemoteKey = Key(id),
                MessageId = (headers["Message-ID"] ?? "").Trim(),
                Subject = headers["Subject"] ?? "",
                From = MimeHelpers.ParseAddresses(headers["From"]).FirstOrDefault() ?? new EmailAddress(""),
                To = MimeHelpers.ParseAddresses(headers["To"]), Cc = MimeHelpers.ParseAddresses(headers["Cc"]),
                Date = millis > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime : DateTime.UtcNow,
                Flags = FlagsOf(labels), Snippet = System.Net.WebUtility.HtmlDecode((string?)m["snippet"] ?? ""),
                HasAttachments = (headers["Content-Type"] ?? "").StartsWith("multipart/mixed", StringComparison.OrdinalIgnoreCase),
                Size = (int?)m["sizeEstimate"] ?? 0,
                IsBulk = labels.Any(BulkLabels.Contains) || headers.Contains("List-Unsubscribe"),
            };
        });
        return list.OrderByDescending(m => m.Date).ToList();
    }

    public async Task<IReadOnlyList<MessageRef>> ListRefsAsync(Folder folder, FetchQuery query, CancellationToken ct = default) =>
        (await ListIdsAsync(folder, query, ct)).Select(id => new MessageRef(id, Key(id))).ToList();

    public async Task<IReadOnlyDictionary<string, MessageState>> FetchStatesAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default)
    {
        var states = await ParallelAsync(remoteIds, async id =>
        {
            var m = await ApiAsync(HttpMethod.Get, $"messages/{id}", [new("format", "minimal"), new("fields", "id,labelIds,sizeEstimate")], ct: ct);
            var labels = (m["labelIds"]?.AsArray() ?? []).Select(x => (string?)x).OfType<string>();
            return (Id: id, State: new MessageState(FlagsOf(labels), (int?)m["sizeEstimate"] ?? 0));
        });
        return states.ToDictionary(s => s.Id, s => s.State);
    }

    public async Task<byte[]> FetchRawAsync(Folder folder, string remoteId, CancellationToken ct = default)
    {
        var m = await ApiAsync(HttpMethod.Get, $"messages/{remoteId}", [new("format", "raw"), new("fields", "raw")], ct: ct);
        var raw = (string?)m["raw"] ?? throw new MailException("Gmail non ha restituito il messaggio.");
        return Base64Url.Decode(raw);
    }

    public async Task<ISet<string>> ExistingMessageIdsAsync(Folder folder, ISet<string> among, CancellationToken ct = default)
    {
        var found = await ParallelAsync(among, async mid =>
        {
            var bare = mid.Trim('<', '>', ' ');
            if (bare.Length == 0) return null;
            var page = await ApiAsync(HttpMethod.Get, "messages", [new("q", $"rfc822msgid:{bare}"), new("maxResults", "1"), new("includeSpamTrash", "true")], ct: ct);
            return (page["messages"]?.AsArray().Count ?? 0) > 0 ? mid : null;
        });
        return found.OfType<string>().ToHashSet();
    }

    // MARK: Modifiche

    private async Task ModifyAsync(IReadOnlyList<string> ids, IReadOnlyList<string> add, IReadOnlyList<string> remove, CancellationToken ct)
    {
        if (ids.Count == 0 || (add.Count == 0 && remove.Count == 0)) return;
        foreach (var chunk in ids.Chunked(500))
            await ApiAsync(HttpMethod.Post, "messages/batchModify", json: new { ids = chunk, addLabelIds = add, removeLabelIds = remove }, ct: ct);
    }

    public Task SetFlagsAsync(Folder folder, IReadOnlyList<string> remoteIds, MailFlags add, MailFlags remove, CancellationToken ct = default)
    {
        var plus = new List<string>(); var minus = new List<string>();
        if (add.HasFlag(MailFlags.Seen)) minus.Add("UNREAD");
        if (remove.HasFlag(MailFlags.Seen)) plus.Add("UNREAD");
        if (add.HasFlag(MailFlags.Flagged)) plus.Add("STARRED");
        if (remove.HasFlag(MailFlags.Flagged)) minus.Add("STARRED");
        return ModifyAsync(remoteIds, plus, minus, ct);
    }

    public Task MoveAsync(Folder folder, IReadOnlyList<string> remoteIds, Folder to, CancellationToken ct = default)
    {
        if (to.Role == FolderRole.Trash) return TrashAsync(folder, remoteIds, ct);
        return ModifyAsync(remoteIds, to.Path == AllPath ? [] : [to.Path], folder.Path == AllPath ? [] : [folder.Path], ct);
    }

    public async Task TrashAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default)
    {
        if (folder.Role == FolderRole.Trash)
        {
            foreach (var chunk in remoteIds.Chunked(500)) await ApiAsync(HttpMethod.Post, "messages/batchDelete", json: new { ids = chunk }, ct: ct);
            return;
        }
        await ParallelAsync(remoteIds, async id => await ApiAsync(HttpMethod.Post, $"messages/{id}/trash", ct: ct));
    }

    public Task ArchiveAsync(Folder folder, IReadOnlyList<string> remoteIds, CancellationToken ct = default) =>
        ModifyAsync(remoteIds, [], ["INBOX"], ct);

    public async Task AppendAsync(byte[] raw, Folder to, MailFlags flags, DateTime? date, CancellationToken ct = default)
    {
        var labels = to.Path == AllPath ? new List<string>() : [to.Path];
        if (!flags.HasFlag(MailFlags.Seen)) labels.Add("UNREAD");
        if (flags.HasFlag(MailFlags.Flagged)) labels.Add("STARRED");
        List<KeyValuePair<string, string>> source = [new("internalDateSource", "dateHeader")];
        if (raw.Length < 3_000_000)
        {
            await ApiAsync(HttpMethod.Post, "messages", source, new { raw = Base64Url.Encode(raw), labelIds = labels }, ct: ct);
        }
        else
        {
            var created = await ApiAsync(HttpMethod.Post, "messages", [.. source, new("uploadType", "media")], rawBody: raw, upload: true, ct: ct);
            if ((string?)created["id"] is { } id) await ModifyAsync([id], labels, flags.HasFlag(MailFlags.Seen) ? ["UNREAD"] : [], ct);
        }
    }

    public async Task<Folder> CreateFolderAsync(string name, CancellationToken ct = default)
    {
        var l = await ApiAsync(HttpMethod.Post, "labels", json: new { name, labelListVisibility = "labelShow", messageListVisibility = "show" }, ct: ct);
        var id = (string?)l["id"] ?? throw new MailException("Gmail non ha creato l'etichetta.");
        return new Folder(Account.Id, id, name, FolderRole.Other);
    }

    public async Task<bool> SendAsync(byte[] raw, string from, IReadOnlyList<string> recipients, bool deliveryReceipt, CancellationToken ct = default)
    {
        if (raw.Length < 3_000_000) await ApiAsync(HttpMethod.Post, "messages/send", json: new { raw = Base64Url.Encode(raw) }, ct: ct);
        else await ApiAsync(HttpMethod.Post, "messages/send", [new("uploadType", "media")], rawBody: raw, upload: true, ct: ct);
        // L'API Gmail non offre le ricevute di consegna.
        return !deliveryReceipt;
    }
}
