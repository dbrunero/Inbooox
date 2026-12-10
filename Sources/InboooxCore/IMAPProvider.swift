import Foundation

public final class IMAPProvider: MailProvider, @unchecked Sendable {
    public let account: Account
    private let connection: IMAPConnection
    private let password: @Sendable () -> String?
    private let lock = NSLock()
    private var cachedFolders: [MailFolder] = []

    static let headerItems = "UID FLAGS INTERNALDATE RFC822.SIZE BODY.PEEK[HEADER.FIELDS (FROM TO CC SUBJECT DATE MESSAGE-ID CONTENT-TYPE LIST-UNSUBSCRIBE LIST-ID PRECEDENCE)]"

    public init(account: Account, password: @escaping @Sendable () -> String?) {
        self.account = account
        self.password = password
        connection = IMAPConnection(host: account.imapHost, port: account.imapPort, security: account.imapSecurity,
                                    username: account.username.isEmpty ? account.email : account.username, password: password)
    }

    // MARK: Cartelle

    static func role(path: String, flags: [String]) -> FolderRole {
        if path.uppercased() == "INBOX" { return .inbox }
        let f = Set(flags.map { $0.lowercased() })
        if f.contains("\\sent") { return .sent }
        if f.contains("\\drafts") { return .drafts }
        if f.contains("\\trash") { return .trash }
        if f.contains("\\junk") { return .spam }
        if f.contains("\\archive") || f.contains("\\all") { return .archive }
        if f.contains("\\flagged") { return .starred }
        let name = IMAPUTF7.decode(path).lowercased()
        let last = name.components(separatedBy: CharacterSet(charactersIn: "/.")).last ?? name
        if ["sent", "sent items", "sent messages", "inviata", "posta inviata", "inviati"].contains(last) { return .sent }
        if ["drafts", "bozze", "draft"].contains(last) { return .drafts }
        if ["trash", "cestino", "deleted items", "deleted messages", "posta eliminata"].contains(last) { return .trash }
        if ["spam", "junk", "junk e-mail", "posta indesiderata", "indesiderata"].contains(last) { return .spam }
        if ["archive", "archivio", "archives"].contains(last) { return .archive }
        return .other
    }

    public func listFolders() async throws -> [MailFolder] {
        let boxes = try await connection.listMailboxes()
        var folders = boxes.map { box -> MailFolder in
            let role = Self.role(path: box.path, flags: box.flags)
            let decoded = IMAPUTF7.decode(box.path)
            var name = decoded.components(separatedBy: box.delimiter).last ?? decoded
            if role == .inbox { name = "Posta in arrivo" }
            return MailFolder(accountID: account.id, path: box.path, name: name, role: role, unread: box.unseen, total: box.messages)
        }
        // Un solo ruolo "speciale" per account: i doppioni tornano cartelle normali.
        var seen = Set<FolderRole>()
        for i in folders.indices where folders[i].role != .other {
            if seen.contains(folders[i].role) { folders[i].role = .other } else { seen.insert(folders[i].role) }
        }
        folders.sort { ($0.role.sortOrder, $0.name.lowercased()) < ($1.role.sortOrder, $1.name.lowercased()) }
        lock.lock(); cachedFolders = folders; lock.unlock()
        return folders
    }

    private func folder(role: FolderRole) async throws -> MailFolder? {
        lock.lock(); var folders = cachedFolders; lock.unlock()
        if folders.isEmpty { folders = try await listFolders() }
        return folders.first { $0.role == role }
    }

    // MARK: Lettura

    private static let searchDate: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "d-MMM-yyyy"
        return f
    }()

    static func criteria(_ q: FetchQuery) -> String {
        var c: [String] = []
        if let s = q.since { c.append("SINCE \(searchDate.string(from: s))") }
        if let b = q.before { c.append("BEFORE \(searchDate.string(from: b))") }
        if q.flaggedOnly { c.append("FLAGGED") }
        if q.unreadOnly { c.append("UNSEEN") }
        return c.isEmpty ? "ALL" : c.joined(separator: " ")
    }

    static func flags(_ names: [String]) -> MessageFlags {
        var f: MessageFlags = []
        for n in names.map({ $0.lowercased() }) {
            if n == "\\seen" { f.insert(.seen) }
            if n == "\\flagged" { f.insert(.flagged) }
            if n == "\\answered" { f.insert(.answered) }
            if n == "\\draft" { f.insert(.draft) }
            if n == "\\deleted" { f.insert(.deleted) }
        }
        return f
    }

    static func names(_ flags: MessageFlags) -> [String] {
        var n: [String] = []
        if flags.contains(.seen) { n.append("\\Seen") }
        if flags.contains(.flagged) { n.append("\\Flagged") }
        if flags.contains(.answered) { n.append("\\Answered") }
        if flags.contains(.draft) { n.append("\\Draft") }
        return n
    }

    private func key(_ folder: MailFolder, _ validity: UInt32, _ uid: UInt32) -> String {
        "imap|\(account.email)|\(folder.path)|\(validity)|\(uid)"
    }

    private func uids(_ ids: [String]) -> [UInt32] { ids.compactMap { UInt32($0) } }

    public func fetchSummaries(folder: MailFolder, query: FetchQuery) async throws -> [MessageSummary] {
        let found = try await connection.search(mailbox: folder.path, criteria: Self.criteria(query))
        let wanted = query.limit.map { Array(found.uids.suffix($0)) } ?? found.uids
        let metas = try await connection.fetch(mailbox: folder.path, uids: wanted, items: Self.headerItems)
        return metas.map { m in
            let h = MIMEHeaders(data: m.body ?? Data())
            let contentType = (h["Content-Type"] ?? "").lowercased()
            return MessageSummary(
                accountID: account.id, folderID: folder.id, remoteID: String(m.uid), remoteKey: key(folder, found.uidValidity, m.uid),
                messageID: (h["Message-ID"] ?? "").trimmingCharacters(in: .whitespaces),
                subject: MIMECoding.decodeEncodedWords(h["Subject"] ?? ""),
                from: MIMECoding.parseAddresses(h["From"]).first ?? MailAddress(email: ""),
                to: MIMECoding.parseAddresses(h["To"]), cc: MIMECoding.parseAddresses(h["Cc"]),
                date: MIMECoding.parseDate(h["Date"]) ?? m.internalDate ?? Date(),
                flags: Self.flags(m.flags), hasAttachments: contentType.hasPrefix("multipart/mixed"),
                size: m.size, isBulk: ParsedMessage.looksBulk(h))
        }.sorted { $0.date > $1.date }
    }

    public func listRefs(folder: MailFolder, query: FetchQuery) async throws -> [MessageRef] {
        let found = try await connection.search(mailbox: folder.path, criteria: Self.criteria(query))
        let wanted = query.limit.map { Array(found.uids.suffix($0)) } ?? found.uids
        return wanted.map { MessageRef(remoteID: String($0), remoteKey: key(folder, found.uidValidity, $0)) }
    }

    public func fetchStates(folder: MailFolder, remoteIDs: [String]) async throws -> [String: MessageState] {
        let metas = try await connection.fetch(mailbox: folder.path, uids: uids(remoteIDs), items: "UID FLAGS RFC822.SIZE")
        return Dictionary(metas.map { (String($0.uid), MessageState(flags: Self.flags($0.flags), size: $0.size)) }, uniquingKeysWith: { a, _ in a })
    }

    public func fetchRaw(folder: MailFolder, remoteID: String) async throws -> Data {
        let metas = try await connection.fetch(mailbox: folder.path, uids: uids([remoteID]), items: "UID BODY.PEEK[]")
        guard let body = metas.first?.body else { throw MailError("Il messaggio non è più sul server.") }
        return body
    }

    public func existingMessageIDs(folder: MailFolder, among: Set<String>) async throws -> Set<String> {
        guard !among.isEmpty else { return [] }
        let found = try await connection.search(mailbox: folder.path, criteria: "ALL")
        let metas = try await connection.fetch(mailbox: folder.path, uids: found.uids, items: "UID BODY.PEEK[HEADER.FIELDS (MESSAGE-ID)]")
        let present = Set(metas.compactMap { MIMEHeaders(data: $0.body ?? Data())["Message-ID"]?.trimmingCharacters(in: .whitespaces) })
        return among.intersection(present)
    }

    // MARK: Modifiche

    public func setFlags(folder: MailFolder, remoteIDs: [String], add: MessageFlags, remove: MessageFlags) async throws {
        try await connection.store(mailbox: folder.path, uids: uids(remoteIDs), flags: Self.names(add), add: true)
        try await connection.store(mailbox: folder.path, uids: uids(remoteIDs), flags: Self.names(remove), add: false)
    }

    public func move(folder: MailFolder, remoteIDs: [String], to: MailFolder) async throws {
        try await connection.move(mailbox: folder.path, uids: uids(remoteIDs), to: to.path)
    }

    public func trash(folder: MailFolder, remoteIDs: [String]) async throws {
        if folder.role == .trash {
            try await connection.deletePermanently(mailbox: folder.path, uids: uids(remoteIDs))
        } else if let trash = try await self.folder(role: .trash) {
            try await connection.move(mailbox: folder.path, uids: uids(remoteIDs), to: trash.path)
        } else {
            // L'account non ha un cestino: lo creo, così "elimina" non è mai definitivo per sbaglio.
            _ = try await createFolder(named: "Trash")
            guard let created = try await listFolders().first(where: { $0.role == .trash }) else {
                throw MailError("Impossibile creare la cartella Cestino su questo account.")
            }
            try await connection.move(mailbox: folder.path, uids: uids(remoteIDs), to: created.path)
        }
    }

    public func archive(folder: MailFolder, remoteIDs: [String]) async throws {
        var target = try await self.folder(role: .archive)
        if target == nil {
            target = try await createFolder(named: "Archive")
            _ = try await listFolders()
        }
        try await connection.move(mailbox: folder.path, uids: uids(remoteIDs), to: target!.path)
    }

    public func append(raw: Data, to: MailFolder, flags: MessageFlags, date: Date?) async throws {
        try await connection.append(mailbox: to.path, raw: raw, flags: Self.names(flags), date: date)
    }

    public func createFolder(named: String) async throws -> MailFolder {
        let path = IMAPUTF7.encode(named)
        try await connection.create(mailbox: path)
        return MailFolder(accountID: account.id, path: path, name: named, role: Self.role(path: path, flags: []))
    }

    public func send(raw: Data, from: String, recipients: [String], deliveryReceipt: Bool) async throws -> Bool {
        guard let pw = password(), !pw.isEmpty else { throw MailError("Password mancante per \(account.email).") }
        let honored = try await SMTPClient.send(host: account.smtpHost, port: account.smtpPort, security: account.smtpSecurity,
                                  username: account.username.isEmpty ? account.email : account.username, password: pw,
                                  from: from, recipients: recipients, raw: raw, deliveryReceipt: deliveryReceipt)
        if let sent = try? await folder(role: .sent), account.imapHost.lowercased() != "imap.gmail.com" {
            try? await append(raw: raw, to: sent, flags: .seen, date: Date())
        }
        return honored
    }
}
