using System.Text;
using Inbooox.Core;
using Xunit;

namespace Inbooox.Core.Tests;

internal static class Temp
{
    public static string Dir()
    {
        var d = Path.Combine(Path.GetTempPath(), "inbooox-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}

public class MimeTests
{
    [Fact]
    public void BuildAndParseRoundTrip()
    {
        var o = new OutgoingMessage
        {
            From = new EmailAddress("Nicolò Bàrbaro", "nico@example.com"),
            To = [new EmailAddress("Zoë", "zoe@example.com")],
            Cc = [new EmailAddress("cc@example.com")],
            Bcc = [new EmailAddress("nascosto@example.com")],
            Subject = "Riunione di giovedì: perché è importante",
            TextBody = "Ciao Zoë,\n\nci vediamo giovedì.\n.riga con punto\nFrom qui",
            Priority = MailPriority.High,
            RequestReadReceipt = true,
        };
        o.Attachments.Add(new OutgoingAttachment { FileName = "città.bin", MimeType = "application/octet-stream", Data = Enumerable.Range(0, 300).Select(i => (byte)(i % 251)).ToArray() });
        var raw = o.Build();
        Assert.DoesNotContain("nascosto@example.com", Encoding.UTF8.GetString(raw));
        var p = new ParsedMessage(raw);
        Assert.Equal(o.From, p.From);
        Assert.Equal(o.To, p.To);
        Assert.Equal(o.Subject, p.Subject);
        Assert.Equal(o.TextBody, p.TextBody?.Replace("\r\n", "\n").TrimEnd('\n'));
        Assert.Equal("città.bin", p.Attachments.Single().FileName);
        Assert.Equal(o.Attachments[0].Data, p.Attachments[0].Data);
        Assert.Equal(o.MessageId, p.MessageId);
        Assert.StartsWith("<", p.MessageId);
        Assert.Equal(MailPriority.High, p.Priority);
        Assert.Equal("nico@example.com", p.ReceiptTo?.Email);
        Assert.Equal(["zoe@example.com", "cc@example.com", "nascosto@example.com"], o.Recipients);

        var receipt = ReadReceipt.Build(p, new EmailAddress("Zoë", "zoe@example.com"));
        Assert.NotNull(receipt);
        Assert.Equal("nico@example.com", receipt!.Value.Recipient);
        var mdn = new ParsedMessage(receipt.Value.Raw);
        Assert.Equal("Letto: " + o.Subject, mdn.Subject);
        Assert.Contains("Disposition: manual-action/MDN-sent-manually; displayed", Encoding.UTF8.GetString(receipt.Value.Raw));
        Assert.Null(ReadReceipt.Build(mdn, o.From));
    }

    [Fact]
    public void ParsesEncodedHeadersBulkAndPriority()
    {
        var raw = Encoding.UTF8.GetBytes(string.Join("\r\n",
            "From: =?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Giulia Ferrerò")) + "?= <giulia@example.com>",
            "To: \"Rossi, Mario\" <mario@example.com>, luca@example.com",
            "Subject: =?iso-8859-1?Q?Perch=E9_no?=",
            "Date: Fri, 13 Nov 2026 14:30:00 +0100",
            "Message-ID: <abc@example.com>",
            "List-Unsubscribe: <mailto:stop@example.com>",
            "Importance: low",
            "Content-Type: text/html; charset=utf-8",
            "", "<p>Citt&agrave; <b>bella</b></p>", ""));
        var p = new ParsedMessage(raw);
        Assert.Equal("Giulia Ferrerò", p.From.Name);
        Assert.Equal([new EmailAddress("Rossi, Mario", "mario@example.com"), new EmailAddress("luca@example.com")], p.To);
        Assert.Equal("Perché no", p.Subject);
        Assert.Equal("<abc@example.com>", p.MessageId);
        Assert.True(p.IsBulk);
        Assert.Equal(MailPriority.Low, p.Priority);
        Assert.Equal("Città bella", p.PlainText);
        Assert.Equal(new DateTime(2026, 11, 13, 13, 30, 0, DateTimeKind.Utc), p.Date);
    }

    [Fact]
    public void SignatureInsertionKeepsUserText()
    {
        var lavoro = SignatureInsertion.Block("Mario Rossi\nUfficio tecnico");
        var breve = SignatureInsertion.Block("M.");
        var body = SignatureInsertion.Apply(lavoro, "", "", "");
        body = "Ciao Anna." + body;
        body = SignatureInsertion.Apply(breve, lavoro, body, "");
        Assert.Equal("Ciao Anna.\n\nM.", body);
        Assert.Equal("Ciao Anna.", SignatureInsertion.Apply("", breve, body, ""));
        var quote = "\n\nIl 3 marzo, Anna ha scritto:\n> Ci sei?";
        var reply = "Sì." + SignatureInsertion.Apply(lavoro, "", quote, quote);
        Assert.Equal("Sì." + lavoro + quote, reply);
        Assert.Equal("Sì." + breve + quote, SignatureInsertion.Apply(breve, lavoro, reply, quote));
        var edited = "Sì.\n\nM. (modificata)" + quote;
        Assert.Equal("Sì.\n\nM. (modificata)" + lavoro + quote, SignatureInsertion.Apply(lavoro, breve, edited, quote));
    }
}

public class HtmlMailTests
{
    [Fact]
    public void PlainHtmlRoundTripAndImages()
    {
        var plain = "Ciao <Anna> & co.\n\nIl 3 marzo, \"Bob\" ha scritto:\n> riga  citata\n";
        Assert.Equal(plain, HtmlMail.ToPlain(HtmlMail.Escape(plain)));
        Assert.Equal("Mario Rossi\nTel. 06 123\nLogo",
            HtmlMail.ToPlain("<div>Mario <b>Rossi</b></div><div>Tel. 06&nbsp;123</div><img src=\"x\" alt=\"Logo\">").Trim());
        var uri = HtmlMail.DataUriOf([0x89, 0x50, 0x4E, 0x47, 1, 2, 3], "image/png");
        var html = "<p>Firma</p>" + HtmlMail.ImageTag(uri);
        var (shortHtml, images) = HtmlMail.CollapseImages(html);
        Assert.DoesNotContain("base64", shortHtml);
        Assert.Single(images);
        Assert.Equal(html, HtmlMail.ExpandImages(shortHtml, images));
    }

    [Fact]
    public void SwitchingFormatKeepsSignatureInPlace()
    {
        var quote = "\n\nIl 3 marzo, Anna ha scritto:\n> Ci sei?";
        var sig = new MailSignature { AccountId = "a", Name = "Firma", Text = "Mario", Html = "<b>Mario</b>" };
        var plainBlock = SignatureInsertion.Block(sig.Text);
        var body = "Sì <ci sono>." + plainBlock + quote;
        var htmlBlock = SignatureInsertion.HtmlBlock(sig.Html);
        var toHtml = SignatureInsertion.Convert(body, plainBlock, quote, htmlBlock, HtmlMail.Escape);
        Assert.Equal(htmlBlock, toHtml.Block);
        Assert.StartsWith("Sì &lt;ci sono&gt;.<br>", toHtml.Body);
        var htmlQuote = HtmlMail.Escape(quote);
        Assert.EndsWith(htmlBlock + htmlQuote, toHtml.Body);
        Assert.Equal(body, SignatureInsertion.Convert(toHtml.Body, htmlBlock, htmlQuote, plainBlock, HtmlMail.ToPlain).Body);
        Assert.Equal(toHtml.Body, HtmlMail.Render(body, plainBlock, quote, sig.Html));
        Assert.Null(HtmlMail.Render("Firma cancellata" + quote, plainBlock, quote, sig.Html));
    }

    [Fact]
    public void HtmlMessageWithInlineImageAndAttachment()
    {
        var png = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();
        var uri = HtmlMail.DataUriOf(png, "image/png");
        var o = new OutgoingMessage
        {
            From = new EmailAddress("Mario", "mario@example.com"), To = [new EmailAddress("anna@example.com")],
            Subject = "Firma", TextBody = "Ciao\n\nMario\n[immagine]",
            HtmlBody = "Ciao<br>\n" + SignatureInsertion.HtmlBlock("Mario<br>" + HtmlMail.ImageTag(uri) + HtmlMail.ImageTag(uri)),
            Attachments = [new OutgoingAttachment { FileName = "nota.txt", MimeType = "text/plain", Data = Encoding.UTF8.GetBytes("nota") }],
        };
        var raw = o.Build();
        var text = Encoding.UTF8.GetString(raw);
        Assert.DoesNotContain("data:image", text);
        Assert.Contains("multipart/related", text);
        var p = new ParsedMessage(raw);
        Assert.Equal(o.TextBody, p.TextBody?.Replace("\r\n", "\n").Trim('\n'));
        Assert.Contains("inbooox-signature", p.HtmlBody);
        var inline = p.Attachments.Where(a => a.IsInline).ToList();
        Assert.Single(inline);
        Assert.Equal(png, inline[0].Data);
        Assert.Contains("cid:" + inline[0].ContentId, p.HtmlBody);
        Assert.Equal(["nota.txt"], p.Attachments.Where(a => !a.IsInline).Select(a => a.FileName));
    }
}

public class ReceiptTests
{
    [Fact]
    public void ReadAndDeliveryReceiptsAreMatchedToTheSentMessage()
    {
        var o = new OutgoingMessage
        {
            From = new EmailAddress("Io", "io@example.com"), To = [new EmailAddress("anna@example.com"), new EmailAddress("Bob@Example.com")],
            Subject = "Preventivo", TextBody = "Ciao", RequestReadReceipt = true,
        };
        var sent = new ParsedMessage(o.Build());
        var id = ReceiptParser.Normalize(o.MessageId);

        var mdn = ReadReceipt.Build(sent, new EmailAddress("Anna", "anna@example.com"))!.Value;
        var read = ReceiptParser.Parse(mdn.Raw);
        Assert.Single(read);
        Assert.Equal((id, "anna@example.com", ReceiptKind.Read), (read[0].OriginalMessageId, read[0].Recipient, read[0].Kind));

        var dsn = string.Join("\r\n",
            "From: Mail Delivery System <MAILER-DAEMON@mx.example.com>", "To: io@example.com", "Subject: Successful Mail Delivery Report",
            "Date: Tue, 18 Nov 2026 10:00:00 +0100", "MIME-Version: 1.0", "Content-Type: multipart/report; report-type=delivery-status;", " boundary=\"b1\"", "",
            "--b1", "Content-Type: text/plain", "", "Consegnato.",
            "--b1", "Content-Type: message/delivery-status", "", "Reporting-MTA: dns; mx.example.com", "",
            "Final-Recipient: rfc822; bob@example.com", "Action: delivered", "Status: 2.0.0", "",
            "Final-Recipient: rfc822;<anna@example.com>", "Action: failed", "Status: 5.1.1",
            "--b1", "Content-Type: text/rfc822-headers", "", "Message-ID: " + o.MessageId.ToUpperInvariant(), "Subject: Preventivo", "",
            "--b1--", "");
        var delivery = ReceiptParser.Parse(System.Text.Encoding.UTF8.GetBytes(dsn));
        Assert.Equal([ReceiptKind.Delivered, ReceiptKind.Failed], delivery.Select(d => d.Kind));
        Assert.Equal(["bob@example.com", "anna@example.com"], delivery.Select(d => d.Recipient));
        Assert.All(delivery, d => Assert.Equal(id, d.OriginalMessageId));
        Assert.True(ReceiptParser.MightBeReceipt("Letto: Preventivo", "anna@example.com"));
        Assert.Empty(ReceiptParser.Parse(o.Build()));

        using var store = new MailStore(Temp.Dir());
        store.Track(new TrackedMessage { Id = id, AccountId = "a", Subject = o.Subject, SentAt = DateTime.UtcNow,
                                         Recipients = o.Recipients.Select(r => r.ToLowerInvariant()).ToList(), AskedRead = true, AskedDelivery = true });
        Assert.True(store.Record(read[0]));
        Assert.False(store.Record(read[0]));
        foreach (var d in delivery) store.Record(d);
        Assert.False(store.Record(new ReceiptReport("<altro@x>", "x@y.z", ReceiptKind.Read, DateTime.UtcNow)));
        var t = store.TrackedMessages().Single();
        Assert.Equal(ReceiptKind.Read, t.StatusOf("anna@example.com")?.Kind);
        Assert.Equal(ReceiptKind.Delivered, t.StatusOf("bob@example.com")?.Kind);
        Assert.Equal(1, t.ReadCount);
        Assert.Equal(ReceiptKind.Delivered, t.Overall);
    }
}

public class StoreTests
{
    [Fact]
    public async Task MessagesSearchContactsSpacesRulesSignatures()
    {
        var dir = Temp.Dir();
        using var store = new MailStore(dir);
        var account = new Account { Kind = AccountKind.Demo, Name = "Demo", Email = "demo@example.com" };
        store.Save(account);
        Assert.Equal("demo@example.com", store.Accounts().Single().Email);

        var provider = new DemoProvider(account, null);
        var folders = await provider.ListFoldersAsync();
        store.ReplaceFolders(account.Id, folders);
        Assert.Equal(6, store.Folders().Count);
        var inbox = folders.First(f => f.Role == FolderRole.Inbox);
        var messages = await provider.FetchSummariesAsync(inbox, new FetchQuery());
        store.ReplaceMessages(inbox.Id, messages);
        Assert.Equal(10, store.Messages(inbox.Id).Count);
        Assert.Equal(10, store.Messages(FolderRole.Inbox).Count);
        Assert.Equal(2, store.Messages(MailFlags.Flagged, true).Count);
        Assert.Single(store.Search("preventivo", null));
        store.ReplaceMessages(inbox.Id, messages.Take(4).ToList());
        Assert.Equal(4, store.Messages(inbox.Id).Count);

        store.Harvest(messages.Select(m => m.From).Append(messages[0].From));
        Assert.Equal("giulia.ferrero@example.com", store.SuggestContacts("giulia").First().Email);

        var rule = new MailRule { Field = RuleField.From, Contains = "banca", Action = RuleAction.Move, FolderPath = "Archive" };
        Assert.Equal(["Banca Esempio"], messages.Where(rule.Matches).Select(m => m.From.Name));
        store.Save(rule);
        Assert.Equal(rule.Id, store.Rules().Single().Id);

        var space = new MailSpace { Name = "Casa" };
        store.Save(space);
        var raw = await provider.FetchRawAsync(inbox, messages[0].RemoteId);
        Assert.True(store.AddToSpace(space.Id, raw));
        Assert.False(store.AddToSpace(space.Id, raw));
        Assert.Equal(1, store.SpaceCounts()[space.Id]);
        Assert.Single(store.SpaceMessages(space.Id, "impianto"));

        var sig = new MailSignature { AccountId = account.Id, Name = "Lavoro", Text = "Mario" };
        store.Save(sig);
        store.SetDefaultSignature(account.Id, sig.Id);
        Assert.Equal(sig.Id, store.DefaultSignatures()[account.Id]);
        store.SetDefaultSignature(account.Id, null);
        Assert.Empty(store.DefaultSignatures());

        store.DeleteAccount(account.Id);
        Assert.Empty(store.Folders());
        Assert.Empty(store.Signatures());
    }

    [Fact]
    public void CalendarAndContactFiles()
    {
        var start = new DateTime(2026, 11, 13, 15, 30, 0, DateTimeKind.Local);
        var events = new[]
        {
            new CalendarEvent { Title = "Riunione; con, virgole", Start = start, End = start.AddHours(1), Location = "Sala A", Notes = "Riga 1\nRiga 2" },
            new CalendarEvent { Title = "Ferie", Start = start.Date, End = start.Date.AddDays(2), AllDay = true },
        };
        var parsed = Ics.Parse(Ics.Export(events));
        Assert.Equal(2, parsed.Count);
        Assert.Equal(events[0].Title, parsed[0].Title);
        Assert.Equal(events[0].Start, parsed[0].Start);
        Assert.Equal(events[0].Notes, parsed[0].Notes);
        Assert.True(parsed[1].AllDay);
        Assert.True(events[1].OccursOn(start.Date.AddDays(1)));
        Assert.False(events[1].OccursOn(start.Date.AddDays(2)));

        var back = VCard.Parse(VCard.Export([new Contact { Name = "Anna Verdi", Email = "anna@example.com", Company = "Verdi & Figli" }]));
        Assert.Equal("Anna Verdi", back[0].Name);
        Assert.Equal("Verdi & Figli", back[0].Company);
    }
}

public class ArchiveTests
{
    [Fact]
    public async Task BackupRestoreArchiveSearchAndReconnect()
    {
        var dir = Temp.Dir();
        var account = new Account { Kind = AccountKind.Demo, Name = "Demo", Email = "demo@example.com" };
        var provider = new DemoProvider(account, null);
        var folders = await provider.ListFoldersAsync();
        var inbox = folders.First(f => f.Role == FolderRole.Inbox);
        var trash = folders.First(f => f.Role == FolderRole.Trash);
        var original = await provider.FetchSummariesAsync(inbox, new FetchQuery());
        var root = Path.Combine(dir, "repo");
        var repo = new BackupRepository(root);
        BackupSource[] sources = [new(provider, folders)];

        var first = await BackupEngine.RunAsync(repo, sources, new BackupOptions { Note = "primo" }, _ => { });
        Assert.Equal(15, first.MessageCount);
        Assert.Equal(15, first.NewObjects);
        var second = await BackupEngine.RunAsync(repo, sources, new BackupOptions(), _ => { });
        Assert.Equal(0, second.NewObjects);
        var flagged = await BackupEngine.RunAsync(repo, [new(provider, [inbox])], new BackupOptions { OnlyFlagged = true }, _ => { });
        Assert.Equal(2, flagged.MessageCount);
        var old = await BackupEngine.RunAsync(repo, sources, new BackupOptions { Before = DateTime.Now.AddDays(-365) }, _ => { });
        Assert.Equal(3, old.MessageCount);

        Assert.Equal(15, repo.UniqueCount());
        Assert.Equal(["Preventivo ristrutturazione: versione aggiornata"], repo.SearchAll("impianto elettrico").Select(e => e.Subject));

        // Tre messaggi spariscono dal server; il restore storico li rimette con i loro contrassegni.
        var victims = original.Take(3).ToList();
        await provider.TrashAsync(inbox, victims.Select(v => v.RemoteId).ToList());
        var inTrash = await provider.FetchSummariesAsync(trash, new FetchQuery());
        await provider.TrashAsync(trash, inTrash.Select(m => m.RemoteId).ToList());
        var snapshot = repo.Load(first.Id);
        var inboxEntries = snapshot.Entries.Where(e => e.FolderRole == FolderRole.Inbox).ToList();
        var report = await RestoreEngine.RestoreAsync(repo, inboxEntries, provider, null, true, (_, _) => { });
        Assert.Equal(3, report.Restored);
        Assert.Equal(7, report.Skipped);
        var restored = await provider.FetchSummariesAsync(inbox, new FetchQuery());
        Assert.Equal(original.Select(m => m.MessageId).ToHashSet(), restored.Select(m => m.MessageId).ToHashSet());
        foreach (var v in victims) Assert.Equal(v.Flags, restored.First(m => m.MessageId == v.MessageId).Flags);

        // Archiviazione della posta più vecchia di un anno.
        // Archiviare non toglie nulla dal server: resta sempre una doppia copia.
        var onServer = (await provider.FetchSummariesAsync(inbox, new FetchQuery())).Count;
        var archived = await ArchiveEngine.ArchiveAsync(repo, sources, DateTime.Now.AddDays(-365), "", _ => { });
        Assert.True(archived.IsArchival);
        Assert.Equal(3, archived.MessageCount);
        Assert.Equal(onServer, (await provider.FetchSummariesAsync(inbox, new FetchQuery())).Count);

        // Export mbox e reimport.
        var mbox = Path.Combine(dir, "posta.mbox");
        repo.ExportMbox(snapshot.Entries, mbox);
        var split = BackupRepository.SplitMbox(File.ReadAllBytes(mbox));
        Assert.Equal(15, split.Count);
        Assert.Equal(snapshot.Entries.Select(e => e.MessageId).ToHashSet(), split.Select(r => new ParsedMessage(r).MessageId).ToHashSet());
        Assert.Equal(0, repo.ImportMessages(split, "Vecchia posta", "").NewObjects);
        Assert.Equal(10, repo.ExportEml(inboxEntries, Path.Combine(dir, "eml")));

        // Nuova installazione: si ricollega la cartella e l'indice si ricostruisce.
        var manifestId = repo.Manifest.Id;
        repo.Dispose();
        foreach (var f in Directory.GetFiles(root, "search.sqlite*")) File.Delete(f);
        using var reopened = new BackupRepository(root);
        Assert.Equal(manifestId, reopened.Manifest.Id);
        var verify = reopened.Verify();
        Assert.True(verify.IsHealthy);
        Assert.Equal(15, verify.Reindexed);

        // Importare un altro archivio porta i suoi backup nella timeline, una volta sola.
        using (var other = new BackupRepository(Path.Combine(dir, "altro-disco")))
        {
            var count = reopened.Snapshots().Count;
            var imported = other.ImportArchive(reopened);
            Assert.Equal(count, imported.Snapshots);
            Assert.Equal(15, imported.NewObjects);
            Assert.Equal(0, other.ImportArchive(reopened).Snapshots);
            Assert.All(other.Snapshots(), s => Assert.Equal(reopened.Manifest.Name, s.ImportedFrom));
            Assert.True(other.Verify().IsHealthy);
            Assert.Throws<MailException>(() => reopened.ImportArchive(reopened));
        }
        File.WriteAllText(reopened.ObjectPath(snapshot.Entries[0].Sha256), "rotto");
        Assert.Equal([snapshot.Entries[0].Sha256], reopened.Verify().Corrupted);
    }

    /// <summary>Apre un archivio creato dalla versione Mac (generato dai test Swift con INBOOOX_WRITE_MAC_ARCHIVE).</summary>
    [Fact]
    public async Task ReadsArchiveCreatedOnMac()
    {
        var fixture = Environment.GetEnvironmentVariable("INBOOOX_MAC_ARCHIVE");
        if (string.IsNullOrEmpty(fixture) || !BackupRepository.LooksLikeArchive(fixture)) return;
        using var repo = new BackupRepository(fixture);
        var snapshots = repo.Snapshots();
        Assert.NotEmpty(snapshots);
        var snapshot = repo.Load(snapshots[0].Id);
        Assert.Equal(15, snapshot.Entries.Count);
        Assert.Contains(snapshot.Entries, e => e.FolderRole == FolderRole.Inbox && e.Flags.HasFlag(MailFlags.Flagged));
        Assert.All(snapshot.Entries, e => Assert.NotNull(e.RemoteId));
        Assert.True(repo.Verify().IsHealthy);
        Assert.Single(repo.SearchAll("impianto elettrico"));

        // Ripristino su un account Windows nuovo e vuoto.
        var target = new DemoProvider(new Account { Kind = AccountKind.Demo, Name = "Win", Email = "win@example.com" }, null, seed: false);
        var report = await RestoreEngine.RestoreAsync(repo, snapshot.Entries, target, null, true, (_, _) => { });
        Assert.Equal(15, report.Restored);
    }

    /// <summary>Crea un archivio che i test Swift della versione Mac aprono (INBOOOX_WIN_ARCHIVE).</summary>
    [Fact]
    public async Task WritesArchiveForMac()
    {
        var target = Environment.GetEnvironmentVariable("INBOOOX_WRITE_WIN_ARCHIVE");
        if (string.IsNullOrEmpty(target)) return;
        if (Directory.Exists(target)) Directory.Delete(target, true);
        var provider = new DemoProvider(new Account { Kind = AccountKind.Demo, Name = "Windows", Email = "win@example.com" }, null);
        using var repo = new BackupRepository(target);
        var info = await BackupEngine.RunAsync(repo, [new(provider, await provider.ListFoldersAsync())], new BackupOptions { Note = "da Windows", MaxSizeMb = 25 }, _ => { });
        Assert.Equal(15, info.MessageCount);
    }
}
