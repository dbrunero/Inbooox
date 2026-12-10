import XCTest
@testable import InboooxCore

private func tempDir() -> URL {
    let url = FileManager.default.temporaryDirectory.appendingPathComponent("inbooox-test-" + UUID().uuidString)
    try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
    return url
}

private func b64(_ s: String) -> String { Data(s.utf8).base64EncodedString() }

final class MIMETests: XCTestCase {
    func testParsesMultipartEncodedWordsAndAttachment() {
        let raw = [
            "From: =?UTF-8?B?\(b64("Giulia Ferrerò"))?= <giulia@example.com>",
            "To: \"Rossi, Mario\" <mario@example.com>, luca@example.com",
            "Subject: =?iso-8859-1?Q?Perch=E9_no?=",
            " =?UTF-8?B?\(b64(" €"))?=",
            "Date: Fri, 13 Nov 2026 14:30:00 +0100",
            "Message-ID: <abc@example.com>",
            "List-Unsubscribe: <mailto:stop@example.com>",
            "MIME-Version: 1.0",
            "Content-Type: multipart/mixed; boundary=\"XYZ\"",
            "",
            "--XYZ",
            "Content-Type: multipart/alternative; boundary=ALT",
            "",
            "--ALT",
            "Content-Type: text/plain; charset=iso-8859-1",
            "Content-Transfer-Encoding: quoted-printable",
            "",
            "Citt=E0 e caff=E8 =",
            "continua",
            "--ALT",
            "Content-Type: text/html; charset=utf-8",
            "",
            "<p>Citt&agrave;</p>",
            "--ALT--",
            "--XYZ",
            "Content-Type: application/pdf; name=\"doc.pdf\"",
            "Content-Disposition: attachment; filename*=UTF-8''fattura%20n%C2%B0%201.pdf",
            "Content-Transfer-Encoding: base64",
            "",
            "SGVsbG8=",
            "--XYZ--",
            "",
        ].joined(separator: "\r\n")
        let m = ParsedMessage(raw: Data(raw.utf8))
        XCTAssertEqual(m.from, MailAddress(name: "Giulia Ferrerò", email: "giulia@example.com"))
        XCTAssertEqual(m.to, [MailAddress(name: "Rossi, Mario", email: "mario@example.com"), MailAddress(email: "luca@example.com")])
        XCTAssertEqual(m.subject, "Perché no €")
        XCTAssertEqual(m.messageID, "<abc@example.com>")
        XCTAssertEqual(m.textBody, "Città e caffè continua")
        XCTAssertEqual(m.htmlBody, "<p>Citt&agrave;</p>")
        XCTAssertEqual(m.attachments.count, 1)
        XCTAssertEqual(m.attachments.first?.filename, "fattura n° 1.pdf")
        XCTAssertEqual(m.attachments.first?.data, Data("Hello".utf8))
        XCTAssertTrue(m.isBulk)
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(secondsFromGMT: 0)!
        let parts = calendar.dateComponents([.year, .month, .day, .hour, .minute], from: m.date!)
        XCTAssertEqual([parts.year, parts.month, parts.day, parts.hour, parts.minute], [2026, 11, 13, 13, 30])
    }

    func testBuilderRoundTrip() {
        var out = OutgoingMessage(from: MailAddress(name: "Nicolò Bàrbaro", email: "nico@example.com"),
                                  to: [MailAddress(name: "Zoë", email: "zoe@example.com")],
                                  subject: "Riunione di giovedì: perché è importante, e cosa portare con sé (versione lunga)",
                                  textBody: "Ciao Zoë,\n\nci vediamo giovedì alle 10. Una riga molto lunga per verificare che le interruzioni morbide del quoted-printable non rovinino il testo quando viene ricomposto dal lettore.\n.riga che inizia con un punto\nFrom qui in poi = uguale\n\nA presto ")
        out.cc = [MailAddress(email: "cc@example.com")]
        out.bcc = [MailAddress(email: "nascosto@example.com")]
        out.attachments = [OutgoingAttachment(filename: "città.bin", mimeType: "application/octet-stream", data: Data((0..<300).map { UInt8($0 % 251) }))]
        let raw = out.build()
        XCTAssertFalse(String(decoding: raw, as: UTF8.self).contains("nascosto@example.com"), "il Ccn non deve finire nelle intestazioni")
        let m = ParsedMessage(raw: raw)
        XCTAssertEqual(m.from, out.from)
        XCTAssertEqual(m.to, out.to)
        XCTAssertEqual(m.cc.map(\.email), ["cc@example.com"])
        XCTAssertEqual(m.subject, out.subject)
        XCTAssertEqual(m.textBody?.replacingOccurrences(of: "\r\n", with: "\n").trimmingCharacters(in: .newlines), out.textBody)
        XCTAssertEqual(m.attachments.first?.filename, "città.bin")
        XCTAssertEqual(m.attachments.first?.data, out.attachments[0].data)
        XCTAssertEqual(m.messageID, out.messageID)
        XCTAssertEqual(out.recipients, ["zoe@example.com", "cc@example.com", "nascosto@example.com"])
        let tooLong = raw.split(separator: 10).filter { $0.count > 78 }.map { String(decoding: $0, as: UTF8.self) }
        XCTAssertEqual(tooLong, [], "nessuna riga oltre il limite")
    }

    func testDotStuffing() {
        let stuffed = String(decoding: SMTPClient.dotStuff(Data("a\n.b\r\n..c\r\n".utf8)), as: UTF8.self)
        XCTAssertEqual(stuffed, "a\r\n..b\r\n...c\r\n\r\n")
    }
}

final class IMAPParsingTests: XCTestCase {
    func testFetchResponseWithLiteral() {
        let header = Data("From: a@example.com\r\nSubject: (parentesi) \"virgolette\"\r\n\r\n".utf8)
        let values = IMAPTokenizer.tokenize([
            .text("* 12 FETCH (UID 345 FLAGS (\\Seen \\Flagged) INTERNALDATE \"13-Nov-2026 14:30:00 +0100\" RFC822.SIZE 4286 BODY[HEADER.FIELDS (FROM SUBJECT)] "),
            .literal(header), .text(")"),
        ])
        let metas = IMAPConnection.parseFetch([IMAPResponse(raw: "", values: values)])
        XCTAssertEqual(metas.count, 1)
        XCTAssertEqual(metas[0].uid, 345)
        XCTAssertEqual(metas[0].flags, ["\\Seen", "\\Flagged"])
        XCTAssertEqual(metas[0].size, 4286)
        XCTAssertEqual(metas[0].body, header)
        XCTAssertNotNil(metas[0].internalDate)
        XCTAssertEqual(IMAPProvider.flags(metas[0].flags), [.seen, .flagged])
    }

    func testListAndQuotedStrings() {
        let v = IMAPTokenizer.tokenize([.text("* LIST (\\HasNoChildren \\Sent) \"/\" \"[Gmail]/Posta \\\"inviata\\\"\"")])
        XCTAssertEqual(v[2].list?.compactMap(\.text), ["\\HasNoChildren", "\\Sent"])
        XCTAssertEqual(v[3].text, "/")
        XCTAssertEqual(v[4].text, "[Gmail]/Posta \"inviata\"")
        XCTAssertEqual(IMAPProvider.role(path: "[Gmail]/Posta inviata", flags: ["\\Sent"]), .sent)
        XCTAssertEqual(IMAPProvider.role(path: "INBOX.Cestino", flags: []), .trash)
    }

    func testUTF7AndUIDSets() {
        XCTAssertEqual(IMAPUTF7.decode("Entw&APw-rfe"), "Entwürfe")
        XCTAssertEqual(IMAPUTF7.decode("A &- B"), "A & B")
        for name in ["Bozze è già", "Работа", "Tom & Jerry", "Semplice"] {
            XCTAssertEqual(IMAPUTF7.decode(IMAPUTF7.encode(name)), name)
        }
        XCTAssertEqual(IMAPConnection.uidSet([5, 1, 2, 3, 9, 10, 7]), "1:3,5,7,9:10")
        XCTAssertEqual(IMAPConnection.quote("a\"b\\c"), "\"a\\\"b\\\\c\"")
    }
}

final class BackupTests: XCTestCase {
    func testIncrementalBackupAndHistoricalRestore() async throws {
        let dir = tempDir()
        defer { try? FileManager.default.removeItem(at: dir) }
        let account = Account(kind: .demo, name: "Demo", email: "demo@example.com", displayName: "Demo")
        let provider = DemoProvider(account: account, fileURL: nil)
        let repo = try BackupRepository(root: dir.appendingPathComponent("repo"))
        let folders = try await provider.listFolders()
        let inbox = try XCTUnwrap(folders.first { $0.role == .inbox })
        let trash = try XCTUnwrap(folders.first { $0.role == .trash })
        let original = try await provider.fetchSummaries(folder: inbox, query: FetchQuery())
        XCTAssertEqual(original.count, 10)
        let source = [BackupSource(provider: provider, folders: folders)]

        // Primo snapshot: tutto nuovo.
        let first = try await BackupEngine.run(repo: repo, sources: source, options: BackupOptions(note: "primo"), progress: { _ in })
        XCTAssertEqual(first.messageCount, 15)
        XCTAssertEqual(first.newObjects, 15)

        // Secondo snapshot: niente da riscaricare.
        let second = try await BackupEngine.run(repo: repo, sources: source, options: BackupOptions(), progress: { _ in })
        XCTAssertEqual(second.messageCount, 15)
        XCTAssertEqual(second.newObjects, 0)

        // Filtri.
        let flagged = try await BackupEngine.run(repo: repo, sources: [BackupSource(provider: provider, folders: [inbox])],
                                                 options: BackupOptions(onlyFlagged: true), progress: { _ in })
        XCTAssertEqual(flagged.messageCount, 2)
        let recent = try await BackupEngine.run(repo: repo, sources: source,
                                                options: BackupOptions(since: Date().addingTimeInterval(-365 * 86400)), progress: { _ in })
        XCTAssertEqual(recent.messageCount, 12)
        let old = try await BackupEngine.run(repo: repo, sources: source,
                                             options: BackupOptions(before: Date().addingTimeInterval(-365 * 86400)), progress: { _ in })
        XCTAssertEqual(old.messageCount, 3)

        // Tre messaggi spariscono per sempre dal server.
        let victims = Array(original.prefix(3))
        try await provider.trash(folder: inbox, remoteIDs: victims.map(\.remoteID))
        let inTrash = try await provider.fetchSummaries(folder: trash, query: FetchQuery())
        try await provider.trash(folder: trash, remoteIDs: inTrash.map(\.remoteID))
        let reduced = try await provider.fetchSummaries(folder: inbox, query: FetchQuery())
        XCTAssertEqual(reduced.count, 7)

        // Restore storico dal primo snapshot: tornano solo i mancanti, con i loro contrassegni.
        let snapshot = try repo.load(id: first.id)
        let inboxEntries = snapshot.entries.filter { $0.folderRole == .inbox }
        let report = try await RestoreEngine.restore(repo: repo, entries: inboxEntries, provider: provider, targetFolder: nil,
                                                     skipExisting: true, progress: { _, _ in })
        XCTAssertEqual(report.restored, 3)
        XCTAssertEqual(report.skipped, 7)
        XCTAssertEqual(report.failed, 0)
        let restored = try await provider.fetchSummaries(folder: inbox, query: FetchQuery())
        XCTAssertEqual(Set(restored.map(\.messageID)), Set(original.map(\.messageID)))
        for v in victims {
            XCTAssertEqual(restored.first { $0.messageID == v.messageID }?.flags, v.flags)
        }

        // Ripetere il restore non crea doppioni.
        let again = try await RestoreEngine.restore(repo: repo, entries: inboxEntries, provider: provider, targetFolder: nil,
                                                    skipExisting: true, progress: { _, _ in })
        XCTAssertEqual(again.restored, 0)

        // Restore in una cartella nuova di un altro account.
        let other = DemoProvider(account: Account(kind: .demo, name: "Altro", email: "altro@example.com"), fileURL: nil, seed: false)
        let archiveEntries = snapshot.entries.filter { $0.folderRole == .archive }
        let moved = try await RestoreEngine.restore(repo: repo, entries: archiveEntries, provider: other, targetFolder: nil,
                                                    skipExisting: true, progress: { _, _ in })
        XCTAssertEqual(moved.restored, 1)

        // Export mbox e rilettura.
        let mbox = dir.appendingPathComponent("posta.mbox")
        try repo.exportMbox(entries: snapshot.entries, to: mbox)
        let split = BackupRepository.splitMbox(try Data(contentsOf: mbox))
        XCTAssertEqual(split.count, 15)
        XCTAssertEqual(Set(split.map { ParsedMessage(raw: $0).messageID }), Set(snapshot.entries.map(\.messageID)))
        let imported = try repo.importMessages(split, label: "Vecchia posta", note: "")
        XCTAssertEqual(imported.messageCount, 15)
        XCTAssertEqual(imported.newObjects, 0, "stesso contenuto, nessun nuovo file")
        XCTAssertEqual(try repo.exportEML(entries: inboxEntries, to: dir.appendingPathComponent("eml")), 10)

        // Eliminando tutti gli snapshot l'archivio si svuota.
        XCTAssertEqual(repo.snapshots().count, 6)
        for info in repo.snapshots() { try repo.delete(id: info.id) }
        XCTAssertTrue(repo.snapshots().isEmpty)
        XCTAssertFalse(repo.has(sha: snapshot.entries[0].sha256))
    }

    func testCorruptedObjectIsDetected() throws {
        let dir = tempDir()
        defer { try? FileManager.default.removeItem(at: dir) }
        let repo = try BackupRepository(root: dir)
        let stored = try repo.store(Data("Subject: prova\r\n\r\ncorpo".utf8))
        XCTAssertTrue(stored.isNew)
        XCTAssertFalse(try repo.store(Data("Subject: prova\r\n\r\ncorpo".utf8)).isNew)
        try Data("manomesso".utf8).write(to: repo.objectURL(stored.sha))
        XCTAssertThrowsError(try repo.data(sha: stored.sha))
    }
}

final class StoreTests: XCTestCase {
    func testStoreMessagesSearchAndContacts() async throws {
        let dir = tempDir()
        defer { try? FileManager.default.removeItem(at: dir) }
        let store = try MailStore(directory: dir)
        let account = Account(kind: .demo, name: "Demo", email: "demo@example.com")
        store.save(account: account)
        XCTAssertEqual(store.accounts().map(\.email), ["demo@example.com"])

        let provider = DemoProvider(account: account, fileURL: nil)
        let folders = try await provider.listFolders()
        store.replaceFolders(accountID: account.id, folders)
        XCTAssertEqual(store.folders().count, 6)
        let inbox = folders.first { $0.role == .inbox }!
        let messages = try await provider.fetchSummaries(folder: inbox, query: FetchQuery())
        store.replaceMessages(folderID: inbox.id, with: messages)
        XCTAssertEqual(store.messages(folderID: inbox.id).count, 10)
        XCTAssertEqual(store.messages(role: .inbox).count, 10)
        XCTAssertEqual(store.messages(withFlag: .flagged, set: true).count, 2)
        XCTAssertEqual(store.search("preventivo", folderID: nil).count, 1)

        // Una sincronizzazione successiva con meno messaggi rimuove quelli spariti.
        store.replaceMessages(folderID: inbox.id, with: Array(messages.prefix(4)))
        XCTAssertEqual(store.messages(folderID: inbox.id).count, 4)

        store.harvest(messages.map(\.from) + [messages[0].from])
        XCTAssertEqual(store.suggestContacts("giulia").first?.email, "giulia.ferrero@example.com")
        XCTAssertEqual(store.contacts().count, Set(messages.map(\.from.email)).count)

        // Firme: più d'una per casella, una sola predefinita.
        let lavoro = MailSignature(accountID: account.id, name: "Lavoro", text: "Mario Rossi\nUfficio tecnico")
        let breve = MailSignature(accountID: account.id, name: "Breve", text: "M.")
        store.save(signature: lavoro)
        store.save(signature: breve)
        XCTAssertEqual(store.signatures().map(\.name), ["Lavoro", "Breve"])
        store.setDefaultSignature(accountID: account.id, signatureID: breve.id)
        XCTAssertEqual(store.defaultSignatures()[account.id], breve.id)
        store.setDefaultSignature(accountID: account.id, signatureID: lavoro.id)
        XCTAssertEqual(store.defaultSignatures()[account.id], lavoro.id)
        var edited = lavoro
        edited.text = "Mario Rossi"
        store.save(signature: edited)
        XCTAssertEqual(store.signatures().first?.text, "Mario Rossi")
        XCTAssertEqual(store.defaultSignatures()[account.id], lavoro.id, "modificare il testo non cambia la predefinita")
        store.setDefaultSignature(accountID: account.id, signatureID: nil)
        XCTAssertNil(store.defaultSignatures()[account.id])

        store.deleteAccount(id: account.id)
        XCTAssertTrue(store.folders().isEmpty)
        XCTAssertTrue(store.signatures().isEmpty)
    }

    func testCalendarAndContactFiles() {
        let start = Date(timeIntervalSince1970: 1_794_580_200)
        let events = [
            CalendarEvent(title: "Riunione; con, virgole", start: start, end: start.addingTimeInterval(3600), location: "Sala A", notes: "Riga 1\nRiga 2"),
            CalendarEvent(title: "Ferie", start: Calendar.current.startOfDay(for: start), end: Calendar.current.startOfDay(for: start).addingTimeInterval(2 * 86400), allDay: true),
        ]
        let parsed = ICS.parse(ICS.export(events))
        XCTAssertEqual(parsed.count, 2)
        XCTAssertEqual(parsed[0].title, events[0].title)
        XCTAssertEqual(parsed[0].start, events[0].start)
        XCTAssertEqual(parsed[0].end, events[0].end)
        XCTAssertEqual(parsed[0].notes, events[0].notes)
        XCTAssertTrue(parsed[1].allDay)
        XCTAssertEqual(parsed[1].start, events[1].start)
        XCTAssertTrue(events[1].occurs(on: events[1].start.addingTimeInterval(86400 + 3600)))
        XCTAssertFalse(events[1].occurs(on: events[1].start.addingTimeInterval(2 * 86400 + 3600)))

        let contacts = [Contact(name: "Anna Verdi", email: "anna@example.com", phone: "+39 011 555 0100", company: "Verdi & Figli")]
        let back = VCard.parse(VCard.export(contacts))
        XCTAssertEqual(back.first?.name, "Anna Verdi")
        XCTAssertEqual(back.first?.email, "anna@example.com")
        XCTAssertEqual(back.first?.company, "Verdi & Figli")
    }
}

final class SignatureTests: XCTestCase {
    func testInsertSwitchAndRemoveSignature() {
        let lavoro = SignatureInsertion.block(for: "Mario Rossi\nUfficio tecnico")
        let breve = SignatureInsertion.block(for: "M.")
        XCTAssertEqual(SignatureInsertion.block(for: ""), "")

        // Nuovo messaggio: la firma va in fondo; cambiandola, sostituisce la precedente senza toccare il testo scritto.
        var body = SignatureInsertion.apply(newBlock: lavoro, replacing: "", in: "", quote: "")
        XCTAssertEqual(body, "\n\nMario Rossi\nUfficio tecnico")
        body = "Ciao Anna, ci vediamo domani." + body
        body = SignatureInsertion.apply(newBlock: breve, replacing: lavoro, in: body, quote: "")
        XCTAssertEqual(body, "Ciao Anna, ci vediamo domani.\n\nM.")
        body = SignatureInsertion.apply(newBlock: "", replacing: breve, in: body, quote: "")
        XCTAssertEqual(body, "Ciao Anna, ci vediamo domani.")

        // Risposta: la firma sta sopra il testo citato, anche quando cambia casella.
        let quote = "\n\nIl 3 marzo, Anna ha scritto:\n> Ci sei domani?"
        var reply = SignatureInsertion.apply(newBlock: lavoro, replacing: "", in: quote, quote: quote)
        XCTAssertEqual(reply, lavoro + quote)
        reply = "Sì, a domani." + reply
        reply = SignatureInsertion.apply(newBlock: breve, replacing: lavoro, in: reply, quote: quote)
        XCTAssertEqual(reply, "Sì, a domani." + breve + quote)

        // Se l'utente ha riscritto la firma a mano, la nuova si aggiunge prima della citazione invece di cancellare il suo testo.
        let edited = "Sì." + "\n\nM. (modificata)" + quote
        XCTAssertEqual(SignatureInsertion.apply(newBlock: lavoro, replacing: breve, in: edited, quote: quote),
                       "Sì." + "\n\nM. (modificata)" + lavoro + quote)
    }
}

final class HTMLMailTests: XCTestCase {
    func testPlainHTMLRoundTripAndImages() {
        let plain = "Ciao <Anna> & co.\n\nIl 3 marzo, \"Bob\" ha scritto:\n> riga  citata\n"
        XCTAssertEqual(HTMLMail.toPlain(HTMLMail.escape(plain)), plain)
        XCTAssertEqual(HTMLMail.toPlain("<div>Mario <b>Rossi</b></div><div>Tel. 06&nbsp;123</div><img src=\"x\" alt=\"Logo\">").trimmingCharacters(in: .whitespacesAndNewlines),
                       "Mario Rossi\nTel. 06 123\nLogo")

        let png = Data([0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5])
        let uri = HTMLMail.dataURI(data: png, mimeType: "image/png")
        let html = "<p>Firma</p>" + HTMLMail.imageTag(source: uri)
        let (short, images) = HTMLMail.collapseImages(html)
        XCTAssertFalse(short.contains("base64"))
        XCTAssertEqual(images.count, 1)
        XCTAssertEqual(HTMLMail.expandImages(short, images), html)
    }

    func testSwitchingFormatKeepsSignatureInPlace() {
        let quote = "\n\nIl 3 marzo, Anna ha scritto:\n> Ci sei?"
        let sig = MailSignature(accountID: "a", name: "Firma", text: "Mario", html: "<b>Mario</b>")
        let plainBlock = SignatureInsertion.block(for: sig.text)
        let body = "Sì <ci sono>." + plainBlock + quote
        let htmlBlock = SignatureInsertion.htmlBlock(sig.html)
        let toHTML = SignatureInsertion.convert(body: body, oldBlock: plainBlock, quote: quote, newBlock: htmlBlock, transform: HTMLMail.escape)
        XCTAssertEqual(toHTML.block, htmlBlock)
        XCTAssertTrue(toHTML.body.hasPrefix("Sì &lt;ci sono&gt;.<br>"))
        let htmlQuote = HTMLMail.escape(quote)
        XCTAssertTrue(toHTML.body.hasSuffix(htmlBlock + htmlQuote))
        let back = SignatureInsertion.convert(body: toHTML.body, oldBlock: htmlBlock, quote: htmlQuote, newBlock: plainBlock, transform: HTMLMail.toPlain)
        XCTAssertEqual(back.body, body)

        // Messaggio in testo semplice con firma HTML: si invia anche la versione HTML con la firma formattata.
        let rendered = HTMLMail.render(plainBody: body, signatureBlock: plainBlock, quote: quote, signatureHTML: sig.html)
        XCTAssertEqual(rendered, toHTML.body)
        XCTAssertNil(HTMLMail.render(plainBody: "Firma cancellata" + quote, signatureBlock: plainBlock, quote: quote, signatureHTML: sig.html))
    }

    func testHTMLMessageWithInlineImageAndAttachment() {
        let png = Data((0..<200).map { UInt8($0) })
        let uri = HTMLMail.dataURI(data: png, mimeType: "image/png")
        var out = OutgoingMessage(from: MailAddress(name: "Mario", email: "mario@example.com"), to: [MailAddress(email: "anna@example.com")],
                                  subject: "Firma", textBody: "Ciao\n\nMario\n[immagine]")
        out.htmlBody = "Ciao<br>\n" + SignatureInsertion.htmlBlock("Mario<br>" + HTMLMail.imageTag(source: uri) + HTMLMail.imageTag(source: uri))
        out.attachments = [OutgoingAttachment(filename: "nota.txt", mimeType: "text/plain", data: Data("nota".utf8))]
        let raw = out.build()
        let text = String(decoding: raw, as: UTF8.self)
        XCTAssertFalse(text.contains("data:image"), "le immagini viaggiano come parti cid")
        XCTAssertTrue(text.contains("multipart/alternative") && text.contains("multipart/related") && text.contains("multipart/mixed"))
        let m = ParsedMessage(raw: raw)
        XCTAssertEqual(m.textBody?.replacingOccurrences(of: "\r\n", with: "\n").trimmingCharacters(in: .newlines), out.textBody)
        let html = m.htmlBody ?? ""
        XCTAssertTrue(html.contains("inbooox-signature"))
        let inline = m.attachments.filter(\.isInline)
        XCTAssertEqual(inline.count, 1, "la stessa immagine usata due volte si invia una volta sola")
        XCTAssertEqual(inline.first?.data, png)
        XCTAssertTrue(html.contains("cid:" + (inline.first?.contentID ?? "?")))
        XCTAssertEqual(m.attachments.filter { !$0.isInline }.map(\.filename), ["nota.txt"])
        let tooLong = raw.split(separator: 10).filter { $0.count > 78 }
        XCTAssertEqual(tooLong.count, 0, "nessuna riga oltre il limite")
    }
}

final class ReceiptTests: XCTestCase {
    func testReadAndDeliveryReceiptsAreMatchedToTheSentMessage() throws {
        var out = OutgoingMessage(from: MailAddress(name: "Io", email: "io@example.com"),
                                  to: [MailAddress(email: "anna@example.com"), MailAddress(email: "Bob@Example.com")], subject: "Preventivo", textBody: "Ciao")
        out.requestReadReceipt = true
        let sent = ParsedMessage(raw: out.build())

        // Conferma di lettura (MDN) inviata da Anna, come la costruisce Inbooox stesso.
        let mdn = try XCTUnwrap(ReadReceipt.build(for: sent, from: MailAddress(name: "Anna", email: "anna@example.com")))
        let read = ReceiptParser.parse(mdn.raw)
        XCTAssertEqual(read, [ReceiptReport(originalMessageID: ReceiptParser.normalize(out.messageID), recipient: "anna@example.com", kind: .read, date: read.first?.date ?? Date())])

        // Ricevuta di consegna (DSN) del server, con le intestazioni originali (RET=HDRS).
        let dsn = """
        From: Mail Delivery System <MAILER-DAEMON@mx.example.com>\r
        To: io@example.com\r
        Subject: Successful Mail Delivery Report\r
        Date: Tue, 18 Nov 2026 10:00:00 +0100\r
        MIME-Version: 1.0\r
        Content-Type: multipart/report; report-type=delivery-status;\r
         boundary="b1"\r
        \r
        --b1\r
        Content-Type: text/plain\r
        \r
        Consegnato.\r
        --b1\r
        Content-Type: message/delivery-status\r
        \r
        Reporting-MTA: dns; mx.example.com\r
        \r
        Final-Recipient: rfc822; bob@example.com\r
        Action: delivered\r
        Status: 2.0.0\r
        \r
        Final-Recipient: rfc822;<anna@example.com>\r
        Action: failed\r
        Status: 5.1.1\r
        --b1\r
        Content-Type: text/rfc822-headers\r
        \r
        Message-ID: \(out.messageID.uppercased())\r
        Subject: Preventivo\r
        --b1--\r
        """
        let delivery = ReceiptParser.parse(Data(dsn.utf8))
        XCTAssertEqual(delivery.map(\.kind), [.delivered, .failed])
        XCTAssertEqual(delivery.map(\.recipient), ["bob@example.com", "anna@example.com"])
        XCTAssertEqual(Set(delivery.map(\.originalMessageID)), [ReceiptParser.normalize(out.messageID)])
        XCTAssertTrue(ReceiptParser.mightBeReceipt(subject: "Successful Mail Delivery Report", from: "MAILER-DAEMON@mx.example.com"))
        XCTAssertTrue(ReceiptParser.mightBeReceipt(subject: "Letto: Preventivo", from: "anna@example.com"))
        XCTAssertEqual(ReceiptParser.parse(out.build()), [], "un messaggio normale non è una ricevuta")

        // Lo stato si collega al messaggio inviato.
        let store = try MailStore(directory: FileManager.default.temporaryDirectory.appendingPathComponent("inbooox-ric-\(UUID().uuidString)"))
        store.track(TrackedMessage(id: out.messageID, accountID: "a", subject: out.subject, sentAt: Date(), recipients: out.recipients, askedRead: true, askedDelivery: true))
        XCTAssertTrue(store.record(read[0]))
        XCTAssertFalse(store.record(read[0]), "la stessa ricevuta conta una volta")
        delivery.forEach { store.record($0) }
        XCTAssertFalse(store.record(ReceiptReport(originalMessageID: "<altro@x>", recipient: "x@y.z", kind: .read, date: Date())))
        let tracked = try XCTUnwrap(store.trackedMessages().first)
        XCTAssertEqual(tracked.status(of: "anna@example.com")?.kind, .read)
        XCTAssertEqual(tracked.status(of: "bob@example.com")?.kind, .delivered)
        XCTAssertEqual(tracked.readCount, 1)
        XCTAssertEqual(tracked.overall, .delivered)
    }
}

final class ArchiveTests: XCTestCase {
    func testSearchVerifyReconnectAndArchiveOldMail() async throws {
        let dir = tempDir()
        defer { try? FileManager.default.removeItem(at: dir) }
        let provider = DemoProvider(account: Account(kind: .demo, name: "Demo", email: "demo@example.com"), fileURL: nil)
        let folders = try await provider.listFolders()
        let inbox = folders.first { $0.role == .inbox }!
        let root = dir.appendingPathComponent("archivio")
        let repo = try BackupRepository(root: root)
        _ = try await BackupEngine.run(repo: repo, sources: [BackupSource(provider: provider, folders: folders)], options: BackupOptions(), progress: { _ in })

        // Ricerca nel testo completo, su tutto l'archivio.
        XCTAssertEqual(repo.uniqueCount(), 15)
        XCTAssertEqual(repo.searchAll("impianto elettrico").map(\.subject), ["Preventivo ristrutturazione: versione aggiornata"])
        XCTAssertEqual(repo.searchAll("giulia.ferrero").count, 2)
        XCTAssertEqual(repo.searchAll().count, 15)

        // Archiviazione: la posta più vecchia di un anno finisce nell'archivio e resta anche sul server (doppia copia).
        let cutoff = Date().addingTimeInterval(-365 * 86400)
        let before = try await provider.fetchSummaries(folder: inbox, query: FetchQuery()).count
        let result = try await ArchiveEngine.archive(repo: repo, sources: [BackupSource(provider: provider, folders: folders)], before: cutoff, note: "", progress: { _ in })
        XCTAssertEqual(result.isArchival, true)
        XCTAssertEqual(result.messageCount, 3)
        let afterArchive = try await provider.fetchSummaries(folder: inbox, query: FetchQuery())
        XCTAssertEqual(afterArchive.count, before, "il server non perde nessun messaggio")
        XCTAssertEqual(repo.searchAll("Rinnovo polizza").count, 1)
        let old = try repo.load(id: result.id).entries
        let back = try await RestoreEngine.restore(repo: repo, entries: old, provider: provider, targetFolder: nil, skipExisting: true, progress: { _, _ in })
        XCTAssertEqual(back.restored, 0, "sono già sul server")

        // Nuova installazione: basta ricollegare la cartella, anche senza l'indice di ricerca.
        for suffix in ["", "-wal", "-shm"] { try? FileManager.default.removeItem(at: root.appendingPathComponent("search.sqlite" + suffix)) }
        XCTAssertTrue(BackupRepository.looksLikeArchive(root))
        XCTAssertFalse(BackupRepository.looksLikeArchive(dir))
        let reopened = try BackupRepository(root: root)
        XCTAssertEqual(reopened.manifest.id, repo.manifest.id)
        XCTAssertEqual(reopened.snapshots().count, 2)
        var report = reopened.verify()
        XCTAssertTrue(report.isHealthy)
        XCTAssertEqual(report.objects, 15)
        XCTAssertEqual(report.reindexed, 15)
        XCTAssertEqual(reopened.searchAll("sopralluogo").count, 2, "compare nel corpo di due messaggi")

        // Importare un altro archivio porta i suoi backup nella timeline, una volta sola.
        let other = try BackupRepository(root: dir.appendingPathComponent("altro-disco"))
        let imported = try other.importArchive(from: reopened)
        XCTAssertEqual(imported.snapshots, 2)
        XCTAssertEqual(imported.newObjects, 15)
        XCTAssertEqual(try other.importArchive(from: reopened).snapshots, 0)
        XCTAssertTrue(other.snapshots().allSatisfy { $0.importedFrom == reopened.manifest.name })
        XCTAssertTrue(other.verify().isHealthy)
        XCTAssertEqual(other.searchAll("sopralluogo").count, 2)
        XCTAssertThrowsError(try reopened.importArchive(from: reopened))

        // Un file manomesso viene segnalato.
        try Data("rotto".utf8).write(to: reopened.objectURL(old[0].sha256))
        report = reopened.verify()
        XCTAssertEqual(report.corrupted, [old[0].sha256])
    }

    func testPriorityReceiptsRulesAndSpaces() async throws {
        var out = OutgoingMessage(from: MailAddress(name: "Io", email: "io@example.com"), to: [MailAddress(email: "tu@example.com")], subject: "Urgente", textBody: "Ciao")
        out.priority = .high
        out.requestReadReceipt = true
        let parsed = ParsedMessage(raw: out.build())
        XCTAssertEqual(parsed.priority, .high)
        XCTAssertEqual(parsed.receiptTo?.email, "io@example.com")
        XCTAssertEqual(ParsedMessage(raw: Data("Subject: x\r\nImportance: low\r\n\r\n".utf8)).priority, .low)
        XCTAssertEqual(ParsedMessage(raw: Data("Subject: x\r\n\r\n".utf8)).priority, .normal)

        let receipt = try XCTUnwrap(ReadReceipt.build(for: parsed, from: MailAddress(name: "Tu", email: "tu@example.com")))
        XCTAssertEqual(receipt.recipient, "io@example.com")
        let mdn = ParsedMessage(raw: receipt.raw)
        XCTAssertEqual(mdn.subject, "Letto: Urgente")
        XCTAssertTrue(String(decoding: receipt.raw, as: UTF8.self).contains("Disposition: manual-action/MDN-sent-manually; displayed"))
        XCTAssertNil(ReadReceipt.build(for: mdn, from: out.from), "una conferma non ne chiede un'altra")

        let dir = tempDir()
        defer { try? FileManager.default.removeItem(at: dir) }
        let store = try MailStore(directory: dir)
        let provider = DemoProvider(account: Account(kind: .demo, name: "Demo", email: "demo@example.com"), fileURL: nil)
        let inbox = try await provider.listFolders().first { $0.role == .inbox }!
        let messages = try await provider.fetchSummaries(folder: inbox, query: FetchQuery())

        let rule = MailRule(field: .from, contains: "banca", action: .move, folderPath: "Archive")
        XCTAssertEqual(messages.filter(rule.matches).map(\.from.name), ["Banca Esempio"])
        XCTAssertEqual(messages.filter(MailRule(field: .subject, contains: "PREVENTIVO").matches).count, 1)
        XCTAssertTrue(messages.filter(MailRule(enabled: false, field: .from, contains: "banca").matches).isEmpty)
        store.save(rule: rule)
        XCTAssertEqual(store.rules(), [rule])

        let space = MailSpace(name: "Casa")
        store.save(space: space)
        let raw = try await provider.fetchRaw(folder: inbox, remoteID: messages[0].remoteID)
        XCTAssertTrue(store.addToSpace(space.id, raw: raw))
        XCTAssertFalse(store.addToSpace(space.id, raw: raw), "niente doppioni")
        let saved = store.spaceMessages(space.id)
        XCTAssertEqual(saved.map(\.subject), [messages[0].subject])
        XCTAssertEqual(store.spaceRaw(sha: saved[0].remoteID), raw)
        XCTAssertEqual(store.spaceCounts()[space.id], 1)
        XCTAssertEqual(store.spaceMessages(space.id, search: "impianto").count, 1)
        store.deleteSpace(id: space.id)
        XCTAssertNil(store.spaceRaw(sha: saved[0].remoteID))
    }
}

/// Compatibilità con la versione Windows: stesso formato di archivio nei due sensi.
final class CrossPlatformArchiveTests: XCTestCase {
    func testWriteArchiveForWindows() async throws {
        guard let path = ProcessInfo.processInfo.environment["INBOOOX_WRITE_MAC_ARCHIVE"] else { throw XCTSkip("variabile non impostata") }
        let root = URL(fileURLWithPath: path)
        try? FileManager.default.removeItem(at: root)
        let provider = DemoProvider(account: Account(kind: .demo, name: "Mac", email: "mac@example.com"), fileURL: nil)
        let repo = try BackupRepository(root: root)
        let info = try await BackupEngine.run(repo: repo, sources: [BackupSource(provider: provider, folders: try await provider.listFolders())],
                                              options: BackupOptions(note: "dal Mac"), progress: { _ in })
        XCTAssertEqual(info.messageCount, 15)
    }

    func testReadArchiveCreatedOnWindows() async throws {
        guard let path = ProcessInfo.processInfo.environment["INBOOOX_WIN_ARCHIVE"] else { throw XCTSkip("variabile non impostata") }
        let repo = try BackupRepository(root: URL(fileURLWithPath: path))
        let infos = repo.snapshots()
        XCTAssertEqual(infos.count, 1)
        XCTAssertEqual(infos.first?.note, "da Windows")
        let snapshot = try repo.load(id: infos[0].id)
        XCTAssertEqual(snapshot.options.maxSizeMB, 25)
        XCTAssertEqual(snapshot.entries.count, 15)
        XCTAssertTrue(snapshot.entries.contains { $0.folderRole == .inbox && $0.flags.contains(.flagged) })
        XCTAssertTrue(repo.verify().isHealthy)
        XCTAssertEqual(repo.searchAll("impianto elettrico").count, 1)
        let target = DemoProvider(account: Account(kind: .demo, name: "Mac", email: "mac@example.com"), fileURL: nil, seed: false)
        let report = try await RestoreEngine.restore(repo: repo, entries: snapshot.entries, provider: target, targetFolder: nil,
                                                     skipExisting: true, progress: { _, _ in })
        XCTAssertEqual(report.restored, 15)
    }
}

/// Verifica il trasporto contro server veri, senza credenziali. Si attiva con INBOOOX_LIVE=1.
final class LiveNetworkTests: XCTestCase {
    func testTLSAndStartTLSHandshakes() async throws {
        try XCTSkipUnless(ProcessInfo.processInfo.environment["INBOOOX_LIVE"] == "1", "test di rete disattivato")
        let imap = StreamConnection(host: "imap.gmail.com", port: 993, security: .tls)
        let greeting = String(decoding: try await imap.readLine(), as: UTF8.self)
        XCTAssertTrue(greeting.hasPrefix("* OK"), greeting)
        try await imap.write(Data("A1 LOGOUT\r\n".utf8))
        imap.close()

        let smtp = StreamConnection(host: "smtp.gmail.com", port: 587, security: .starttls)
        let hello = String(decoding: try await smtp.readLine(), as: UTF8.self)
        XCTAssertTrue(hello.hasPrefix("220"), hello)
        try await smtp.write(Data("EHLO localhost\r\n".utf8))
        while true { let l = String(decoding: try await smtp.readLine(), as: UTF8.self); if !l.hasPrefix("250-") { break } }
        try await smtp.write(Data("STARTTLS\r\n".utf8))
        let ready = String(decoding: try await smtp.readLine(), as: UTF8.self)
        XCTAssertTrue(ready.hasPrefix("220"), ready)
        smtp.startTLS()
        try await smtp.write(Data("EHLO localhost\r\n".utf8))
        var lines: [String] = []
        while true { let l = String(decoding: try await smtp.readLine(), as: UTF8.self); lines.append(l); if !l.hasPrefix("250-") { break } }
        XCTAssertTrue(lines.contains { $0.contains("AUTH") }, "dopo STARTTLS il server deve offrire AUTH: \(lines)")
        smtp.close()

        // Credenziali finte: il client deve arrivare al LOGIN e riportare il rifiuto del server.
        let connection = IMAPConnection(host: "imap.gmail.com", port: 993, security: .tls, username: "nessuno@example.invalid", password: { "non-valida" })
        do { _ = try await connection.listMailboxes(); XCTFail("il login doveva fallire") }
        catch let e as MailError { XCTAssertTrue(e.message.contains("Accesso IMAP rifiutato"), e.message) }
    }
}
