import Foundation

public enum AccountKind: String, Codable, Sendable, CaseIterable { case imap, gmail, demo }
public enum ConnectionSecurity: String, Codable, Sendable, CaseIterable { case tls, starttls, none }

public struct Account: Identifiable, Codable, Hashable, Sendable {
    public var id: String
    public var kind: AccountKind
    /// Nome mostrato nella barra laterale.
    public var name: String
    public var email: String
    /// Nome usato come mittente.
    public var displayName: String
    public var username: String
    public var imapHost: String
    public var imapPort: Int
    public var imapSecurity: ConnectionSecurity
    public var smtpHost: String
    public var smtpPort: Int
    public var smtpSecurity: ConnectionSecurity
    public var gmailClientID: String
    public var colorIndex: Int
    public var signature: String

    public init(id: String = UUID().uuidString, kind: AccountKind, name: String, email: String,
                displayName: String = "", username: String = "",
                imapHost: String = "", imapPort: Int = 993, imapSecurity: ConnectionSecurity = .tls,
                smtpHost: String = "", smtpPort: Int = 465, smtpSecurity: ConnectionSecurity = .tls,
                gmailClientID: String = "", colorIndex: Int = 0, signature: String = "") {
        self.id = id; self.kind = kind; self.name = name; self.email = email
        self.displayName = displayName; self.username = username
        self.imapHost = imapHost; self.imapPort = imapPort; self.imapSecurity = imapSecurity
        self.smtpHost = smtpHost; self.smtpPort = smtpPort; self.smtpSecurity = smtpSecurity
        self.gmailClientID = gmailClientID; self.colorIndex = colorIndex; self.signature = signature
    }

    public var sender: MailAddress { MailAddress(name: displayName, email: email) }
}

public enum FolderRole: String, Codable, Sendable, CaseIterable {
    case inbox, starred, sent, drafts, archive, spam, trash, other

    public var sortOrder: Int { FolderRole.allCases.firstIndex(of: self) ?? 99 }
}

public struct MailFolder: Identifiable, Codable, Hashable, Sendable {
    public var id: String
    public var accountID: String
    /// Nome della casella sul server (IMAP) o id dell'etichetta (Gmail).
    public var path: String
    public var name: String
    public var role: FolderRole
    public var unread: Int
    public var total: Int

    public init(accountID: String, path: String, name: String, role: FolderRole, unread: Int = 0, total: Int = 0) {
        self.id = accountID + "|" + path
        self.accountID = accountID; self.path = path; self.name = name
        self.role = role; self.unread = unread; self.total = total
    }
}

public struct MessageFlags: OptionSet, Codable, Hashable, Sendable {
    public let rawValue: Int
    public init(rawValue: Int) { self.rawValue = rawValue }
    public static let seen = MessageFlags(rawValue: 1)
    public static let flagged = MessageFlags(rawValue: 2)
    public static let answered = MessageFlags(rawValue: 4)
    public static let draft = MessageFlags(rawValue: 8)
    public static let deleted = MessageFlags(rawValue: 16)
}

public struct MailAddress: Codable, Hashable, Sendable {
    public var name: String
    public var email: String
    public init(name: String = "", email: String) { self.name = name; self.email = email }
    public var display: String { name.isEmpty ? email : name }
    public var full: String { name.isEmpty ? email : "\(name) <\(email)>" }
}

public struct MessageSummary: Identifiable, Codable, Hashable, Sendable {
    public var id: String
    public var accountID: String
    public var folderID: String
    /// UID IMAP o id del messaggio Gmail.
    public var remoteID: String
    /// Chiave stabile usata dal backup per non riscaricare lo stesso messaggio.
    public var remoteKey: String
    public var messageID: String
    public var subject: String
    public var from: MailAddress
    public var to: [MailAddress]
    public var cc: [MailAddress]
    public var date: Date
    public var flags: MessageFlags
    public var snippet: String
    public var hasAttachments: Bool
    public var size: Int
    /// Newsletter, notifiche automatiche e simili: finiscono in "Altro".
    public var isBulk: Bool

    public init(accountID: String, folderID: String, remoteID: String, remoteKey: String, messageID: String,
                subject: String, from: MailAddress, to: [MailAddress], cc: [MailAddress], date: Date,
                flags: MessageFlags, snippet: String = "", hasAttachments: Bool = false, size: Int = 0, isBulk: Bool = false) {
        self.id = folderID + "|" + remoteID
        self.accountID = accountID; self.folderID = folderID; self.remoteID = remoteID; self.remoteKey = remoteKey
        self.messageID = messageID; self.subject = subject; self.from = from; self.to = to; self.cc = cc
        self.date = date; self.flags = flags; self.snippet = snippet
        self.hasAttachments = hasAttachments; self.size = size; self.isBulk = isBulk
    }
}

public struct FetchQuery: Sendable {
    public var limit: Int?
    public var since: Date?
    public var before: Date?
    public var flaggedOnly: Bool
    public var unreadOnly: Bool
    public init(limit: Int? = nil, since: Date? = nil, before: Date? = nil, flaggedOnly: Bool = false, unreadOnly: Bool = false) {
        self.limit = limit; self.since = since; self.before = before
        self.flaggedOnly = flaggedOnly; self.unreadOnly = unreadOnly
    }
}

public struct MessageRef: Hashable, Sendable {
    public var remoteID: String
    public var remoteKey: String
    public init(remoteID: String, remoteKey: String) { self.remoteID = remoteID; self.remoteKey = remoteKey }
}

public struct MessageState: Sendable {
    public var flags: MessageFlags
    public var size: Int
    public init(flags: MessageFlags, size: Int) { self.flags = flags; self.size = size }
}

public struct MailError: Error, LocalizedError, Sendable {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
}

/// Ogni tipo di account (IMAP, Gmail, demo) espone le stesse operazioni.
public protocol MailProvider: AnyObject, Sendable {
    var account: Account { get }
    func listFolders() async throws -> [MailFolder]
    func fetchSummaries(folder: MailFolder, query: FetchQuery) async throws -> [MessageSummary]
    func listRefs(folder: MailFolder, query: FetchQuery) async throws -> [MessageRef]
    func fetchStates(folder: MailFolder, remoteIDs: [String]) async throws -> [String: MessageState]
    func fetchRaw(folder: MailFolder, remoteID: String) async throws -> Data
    func setFlags(folder: MailFolder, remoteIDs: [String], add: MessageFlags, remove: MessageFlags) async throws
    func move(folder: MailFolder, remoteIDs: [String], to: MailFolder) async throws
    func trash(folder: MailFolder, remoteIDs: [String]) async throws
    func archive(folder: MailFolder, remoteIDs: [String]) async throws
    func append(raw: Data, to: MailFolder, flags: MessageFlags, date: Date?) async throws
    func createFolder(named: String) async throws -> MailFolder
    func existingMessageIDs(folder: MailFolder, among: Set<String>) async throws -> Set<String>
    /// - Returns: `false` se era richiesta la ricevuta di consegna ma questo account non può chiederla.
    func send(raw: Data, from: String, recipients: [String], deliveryReceipt: Bool) async throws -> Bool
}

/// Una firma di una casella di posta. Ogni casella può averne più d'una, con una predefinita.
public struct MailSignature: Identifiable, Codable, Hashable, Sendable {
    public var id: String
    public var accountID: String
    public var name: String
    /// La firma in testo semplice. Per una firma HTML è la sua versione testuale, usata nei messaggi senza formattazione.
    public var text: String
    /// La firma in HTML, con le immagini incorporate come `data:` (vuota = firma solo testo).
    public var html: String
    public init(id: String = UUID().uuidString, accountID: String, name: String, text: String = "", html: String = "") {
        self.id = id; self.accountID = accountID; self.name = name; self.text = text; self.html = html
    }

    public var isHTML: Bool { !html.isEmpty }
    /// L'HTML della firma, anche per quelle solo testo.
    public var htmlContent: String { isHTML ? html : HTMLMail.escape(text) }
}

public enum SignatureInsertion {
    /// Il blocco che finisce nel testo per una firma.
    public static func block(for text: String) -> String { text.isEmpty ? "" : "\n\n" + text }

    /// Sostituisce nel testo il blocco di firma precedente con quello nuovo.
    /// Se il precedente non c'è più, il nuovo va prima del testo citato o, in mancanza, in fondo.
    public static func apply(newBlock: String, replacing oldBlock: String, in body: String, quote: String) -> String {
        var body = body
        if let range = locate(block: oldBlock, in: body, quote: quote) {
            body.replaceSubrange(range, with: newBlock)
        } else if !newBlock.isEmpty {
            if !quote.isEmpty, let range = body.range(of: quote) { body.insert(contentsOf: newBlock, at: range.lowerBound) }
            else { body += newBlock }
        }
        return body
    }

    /// Dove si trova la firma inserita, se è ancora intatta al suo posto: in fondo, o subito prima della citazione.
    public static func locate(block: String, in body: String, quote: String) -> Range<String.Index>? {
        guard !block.isEmpty else { return nil }
        if !quote.isEmpty, let range = body.range(of: block + quote, options: .backwards) {
            return range.lowerBound..<body.index(range.lowerBound, offsetBy: block.count)
        }
        if body.hasSuffix(block) { return body.index(body.endIndex, offsetBy: -block.count)..<body.endIndex }
        return nil
    }

    /// Il blocco di firma in un messaggio HTML.
    public static func htmlBlock(_ signatureHTML: String) -> String {
        signatureHTML.isEmpty ? "" : "<br>\n<br>\n<div class=\"inbooox-signature\">" + signatureHTML + "</div>"
    }

    /// Converte il testo di un messaggio (da semplice a HTML o viceversa) tenendo al suo posto la firma,
    /// che viene sostituita con la sua versione nel nuovo formato. Restituisce anche il blocco di firma inserito.
    public static func convert(body: String, oldBlock: String, quote: String, newBlock: String,
                               transform: (String) -> String) -> (body: String, block: String) {
        guard let r = locate(block: oldBlock, in: body, quote: quote) else { return (transform(body), "") }
        return (transform(String(body[..<r.lowerBound])) + newBlock + transform(String(body[r.upperBound...])), newBlock)
    }
}

/// Raccoglitore locale per progetto: contiene copie di messaggi di qualsiasi account.
public struct MailSpace: Identifiable, Codable, Hashable, Sendable {
    public var id: String
    public var name: String
    public var colorIndex: Int
    public init(id: String = UUID().uuidString, name: String, colorIndex: Int = 0) {
        self.id = id; self.name = name; self.colorIndex = colorIndex
    }
    public var folderID: String { "space|" + id }
}

/// Regola automatica applicata ai nuovi messaggi in arrivo.
public struct MailRule: Identifiable, Codable, Hashable, Sendable {
    public enum Field: String, Codable, Sendable, CaseIterable { case from, to, subject }
    public enum Action: String, Codable, Sendable, CaseIterable { case move, space, markRead, flag }

    public var id: String
    public var enabled: Bool
    /// Vuoto = vale per tutti gli account.
    public var accountID: String
    public var field: Field
    public var contains: String
    public var action: Action
    public var folderPath: String
    public var spaceID: String

    public init(id: String = UUID().uuidString, enabled: Bool = true, accountID: String = "", field: Field = .from, contains: String = "",
                action: Action = .move, folderPath: String = "", spaceID: String = "") {
        self.id = id; self.enabled = enabled; self.accountID = accountID; self.field = field; self.contains = contains
        self.action = action; self.folderPath = folderPath; self.spaceID = spaceID
    }

    public func matches(_ m: MessageSummary) -> Bool {
        let needle = contains.trimmingCharacters(in: .whitespaces).lowercased()
        guard enabled, !needle.isEmpty, accountID.isEmpty || accountID == m.accountID else { return false }
        switch field {
        case .from: return (m.from.name + " " + m.from.email).lowercased().contains(needle)
        case .to: return (m.to + m.cc).contains { ($0.name + " " + $0.email).lowercased().contains(needle) }
        case .subject: return m.subject.lowercased().contains(needle)
        }
    }
}

public extension Array {
    func chunked(_ size: Int) -> [[Element]] {
        guard size > 0 else { return [self] }
        return stride(from: 0, to: count, by: size).map { Array(self[$0..<Swift.min($0 + size, count)]) }
    }
}
