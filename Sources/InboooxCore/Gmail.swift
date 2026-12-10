import Foundation
import Network
import CryptoKit

func base64URL(_ data: Data) -> String {
    data.base64EncodedString().replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "")
}

func base64URLDecode(_ s: String) -> Data? {
    MIMECoding.decodeBase64(s.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/"))
}

// MARK: - OAuth

/// Accesso Google per app desktop: PKCE + reindirizzamento su 127.0.0.1.
public enum GoogleOAuth {
    /// Accesso completo alla posta: serve per poter eliminare definitivamente dal cestino.
    public static let scope = "https://mail.google.com/"
    static let tokenURL = URL(string: "https://oauth2.googleapis.com/token")!

    static func form(_ fields: [String: String]) -> Data {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        return Data(fields.map { "\($0.key)=\($0.value.addingPercentEncoding(withAllowedCharacters: allowed) ?? "")" }.joined(separator: "&").utf8)
    }

    static func postToken(_ fields: [String: String]) async throws -> [String: Any] {
        var request = URLRequest(url: tokenURL)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = form(fields)
        let (data, response) = try await URLSession.shared.data(for: request)
        let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        guard (response as? HTTPURLResponse)?.statusCode == 200 else {
            throw MailError("Google ha rifiutato l'accesso: \(json["error_description"] as? String ?? json["error"] as? String ?? "errore sconosciuto")")
        }
        return json
    }

    /// Apre il browser, aspetta il consenso e restituisce il refresh token.
    public static func authorize(clientID: String, clientSecret: String, emailHint: String,
                                 openURL: @escaping @Sendable (URL) -> Void) async throws -> String {
        let verifier = base64URL(Data((0..<48).map { _ in UInt8.random(in: 0...255) }))
        let challenge = base64URL(Data(SHA256.hash(data: Data(verifier.utf8))))
        let state = UUID().uuidString
        // Ascolta solo sull'interfaccia locale, su una porta libera scelta dal sistema.
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = NWEndpoint.hostPort(host: "127.0.0.1", port: .any)
        let listener = try NWListener(using: parameters)

        let code: String = try await withCheckedThrowingContinuation { continuation in
            let once = OnceBox(continuation)
            listener.newConnectionHandler = { connection in
                connection.start(queue: .global())
                connection.receive(minimumIncompleteLength: 1, maximumLength: 8192) { data, _, _, _ in
                    let request = String(decoding: data ?? Data(), as: UTF8.self)
                    let target = request.components(separatedBy: " ").dropFirst().first ?? ""
                    let items = URLComponents(string: "http://127.0.0.1" + target)?.queryItems ?? []
                    let value = { (name: String) in items.first { $0.name == name }?.value }
                    let ok = value("state") == state && value("code") != nil
                    let body = "<html><body style='font-family:-apple-system;text-align:center;padding-top:80px'><h2>\(ok ? "Accesso completato" : "Accesso non riuscito")</h2><p>Puoi chiudere questa scheda e tornare a Inbooox.</p></body></html>"
                    let response = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: \(body.utf8.count)\r\nConnection: close\r\n\r\n\(body)"
                    connection.send(content: Data(response.utf8), completion: .contentProcessed { _ in connection.cancel() })
                    if target.hasPrefix("/favicon") { return }
                    if ok, let c = value("code") { once.resume(.success(c)) }
                    else { once.resume(.failure(MailError("Accesso Google annullato: \(value("error") ?? "nessun codice ricevuto")"))) }
                }
            }
            listener.stateUpdateHandler = { newState in
                switch newState {
                case .ready:
                    guard let port = listener.port?.rawValue else { return }
                    var c = URLComponents(string: "https://accounts.google.com/o/oauth2/v2/auth")!
                    c.queryItems = [
                        .init(name: "client_id", value: clientID), .init(name: "redirect_uri", value: "http://127.0.0.1:\(port)"),
                        .init(name: "response_type", value: "code"), .init(name: "scope", value: scope),
                        .init(name: "code_challenge", value: challenge), .init(name: "code_challenge_method", value: "S256"),
                        .init(name: "access_type", value: "offline"), .init(name: "prompt", value: "consent"),
                        .init(name: "state", value: state), .init(name: "login_hint", value: emailHint),
                    ]
                    openURL(c.url!)
                case .failed(let error):
                    once.resume(.failure(MailError("Impossibile aprire la porta locale per l'accesso: \(error.localizedDescription)")))
                default: break
                }
            }
            listener.start(queue: .global())
            DispatchQueue.global().asyncAfter(deadline: .now() + 300) {
                once.resume(.failure(MailError("Tempo scaduto in attesa dell'accesso Google.")))
            }
        }
        let port = listener.port?.rawValue ?? 0
        listener.cancel()

        var fields = ["client_id": clientID, "code": code, "code_verifier": verifier,
                      "grant_type": "authorization_code", "redirect_uri": "http://127.0.0.1:\(port)"]
        if !clientSecret.isEmpty { fields["client_secret"] = clientSecret }
        let json = try await postToken(fields)
        guard let refresh = json["refresh_token"] as? String else { throw MailError("Google non ha restituito un token di aggiornamento.") }
        return refresh
    }
}

final class OnceBox<T>: @unchecked Sendable {
    private var continuation: CheckedContinuation<T, Error>?
    private let lock = NSLock()
    init(_ c: CheckedContinuation<T, Error>) { continuation = c }
    func resume(_ result: Result<T, Error>) {
        lock.lock(); let c = continuation; continuation = nil; lock.unlock()
        c?.resume(with: result)
    }
}

actor GoogleTokenProvider {
    private let clientID: String
    private let secrets: @Sendable () -> (refresh: String?, secret: String?)
    private var token: String?
    private var expiry = Date.distantPast

    init(clientID: String, secrets: @escaping @Sendable () -> (refresh: String?, secret: String?)) {
        self.clientID = clientID; self.secrets = secrets
    }

    func accessToken() async throws -> String {
        if let token, expiry > Date().addingTimeInterval(60) { return token }
        let s = secrets()
        guard let refresh = s.refresh, !refresh.isEmpty else {
            throw MailError("Account Gmail non collegato. Apri Impostazioni › Account e premi \"Collega a Google\".")
        }
        var fields = ["client_id": clientID, "refresh_token": refresh, "grant_type": "refresh_token"]
        if let secret = s.secret, !secret.isEmpty { fields["client_secret"] = secret }
        let json = try await GoogleOAuth.postToken(fields)
        guard let access = json["access_token"] as? String else { throw MailError("Token Google non valido.") }
        token = access
        expiry = Date().addingTimeInterval(TimeInterval(json["expires_in"] as? Int ?? 3000))
        return access
    }
}

// MARK: - Provider

public final class GmailProvider: MailProvider, @unchecked Sendable {
    public let account: Account
    private let tokens: GoogleTokenProvider
    static let allPath = "ALL"
    static let systemNames: [String: (String, FolderRole)] = [
        "INBOX": ("Posta in arrivo", .inbox), "STARRED": ("Speciali", .starred), "SENT": ("Inviata", .sent),
        "DRAFT": ("Bozze", .drafts), "SPAM": ("Spam", .spam), "TRASH": ("Cestino", .trash),
    ]
    static let bulkLabels: Set<String> = ["CATEGORY_PROMOTIONS", "CATEGORY_SOCIAL", "CATEGORY_UPDATES", "CATEGORY_FORUMS"]

    public init(account: Account, secrets: @escaping @Sendable () -> (refresh: String?, secret: String?)) {
        self.account = account
        tokens = GoogleTokenProvider(clientID: account.gmailClientID, secrets: secrets)
    }

    private func api(_ method: String, _ path: String, query: [URLQueryItem] = [], json: Any? = nil,
                     rawBody: Data? = nil, upload: Bool = false) async throws -> [String: Any] {
        var c = URLComponents(string: "https://gmail.googleapis.com/\(upload ? "upload/" : "")gmail/v1/users/me/\(path)")!
        if !query.isEmpty { c.queryItems = query }
        var lastError = "errore sconosciuto"
        for attempt in 0..<4 {
            var request = URLRequest(url: c.url!)
            request.httpMethod = method
            request.setValue("Bearer \(try await tokens.accessToken())", forHTTPHeaderField: "Authorization")
            if let json {
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.httpBody = try JSONSerialization.data(withJSONObject: json)
            } else if let rawBody {
                request.setValue("message/rfc822", forHTTPHeaderField: "Content-Type")
                request.httpBody = rawBody
            }
            let (data, response) = try await URLSession.shared.data(for: request)
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            let object = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
            if (200..<300).contains(status) { return object }
            lastError = ((object["error"] as? [String: Any])?["message"] as? String) ?? "HTTP \(status)"
            guard status == 429 || status >= 500 || (status == 403 && lastError.lowercased().contains("rate")) else { break }
            try await Task.sleep(nanoseconds: UInt64(pow(2.0, Double(attempt)) * 600_000_000))
        }
        throw MailError("Gmail: \(lastError)")
    }

    /// Esegue un'operazione per elemento con poche richieste in parallelo.
    private func parallel<T: Sendable>(_ ids: [String], width: Int = 6, _ body: @escaping @Sendable (String) async throws -> T) async throws -> [T] {
        var results: [T] = []
        for chunk in ids.chunked(width) {
            try await withThrowingTaskGroup(of: T.self) { group in
                for id in chunk { group.addTask { try await body(id) } }
                for try await r in group { results.append(r) }
            }
        }
        return results
    }

    // MARK: Cartelle

    public func listFolders() async throws -> [MailFolder] {
        let labels = (try await api("GET", "labels")["labels"] as? [[String: Any]]) ?? []
        var shown: [(id: String, name: String, role: FolderRole)] = []
        for l in labels {
            guard let id = l["id"] as? String, let name = l["name"] as? String else { continue }
            if let sys = Self.systemNames[id] { shown.append((id, sys.0, sys.1)) }
            else if (l["type"] as? String) == "user" { shown.append((id, name, .other)) }
        }
        let counted = try await parallel(shown.map(\.id)) { [self] id -> (String, Int, Int) in
            let d = try await api("GET", "labels/\(id)")
            return (id, d["messagesUnread"] as? Int ?? 0, d["messagesTotal"] as? Int ?? 0)
        }
        let counts = Dictionary(counted.map { ($0.0, ($0.1, $0.2)) }, uniquingKeysWith: { a, _ in a })
        var folders = shown.map { MailFolder(accountID: account.id, path: $0.id, name: $0.name, role: $0.role,
                                             unread: counts[$0.id]?.0 ?? 0, total: counts[$0.id]?.1 ?? 0) }
        folders.append(MailFolder(accountID: account.id, path: Self.allPath, name: "Tutti i messaggi", role: .archive))
        folders.sort { ($0.role.sortOrder, $0.name.lowercased()) < ($1.role.sortOrder, $1.name.lowercased()) }
        return folders
    }

    // MARK: Lettura

    private func listIDs(folder: MailFolder, query: FetchQuery) async throws -> [String] {
        var q: [String] = []
        if let s = query.since { q.append("after:\(Int(s.timeIntervalSince1970))") }
        if let b = query.before { q.append("before:\(Int(b.timeIntervalSince1970))") }
        if query.flaggedOnly { q.append("is:starred") }
        if query.unreadOnly { q.append("is:unread") }
        var ids: [String] = []
        var pageToken: String?
        repeat {
            var items = [URLQueryItem(name: "maxResults", value: String(min(500, query.limit ?? 500)))]
            if folder.path != Self.allPath { items.append(.init(name: "labelIds", value: folder.path)) }
            if folder.role == .spam || folder.role == .trash { items.append(.init(name: "includeSpamTrash", value: "true")) }
            if !q.isEmpty { items.append(.init(name: "q", value: q.joined(separator: " "))) }
            if let pageToken { items.append(.init(name: "pageToken", value: pageToken)) }
            let page = try await api("GET", "messages", query: items)
            ids += ((page["messages"] as? [[String: Any]]) ?? []).compactMap { $0["id"] as? String }
            pageToken = page["nextPageToken"] as? String
            if let limit = query.limit, ids.count >= limit { ids = Array(ids.prefix(limit)); break }
        } while pageToken != nil
        return ids
    }

    static func flags(labels: [String]) -> MessageFlags {
        var f: MessageFlags = []
        if !labels.contains("UNREAD") { f.insert(.seen) }
        if labels.contains("STARRED") { f.insert(.flagged) }
        if labels.contains("DRAFT") { f.insert(.draft) }
        return f
    }

    public func fetchSummaries(folder: MailFolder, query: FetchQuery) async throws -> [MessageSummary] {
        let ids = try await listIDs(folder: folder, query: query)
        let wanted = ["From", "To", "Cc", "Subject", "Date", "Message-ID", "Content-Type", "List-Unsubscribe"]
        let summaries = try await parallel(ids) { [self] id -> MessageSummary in
            var items = [URLQueryItem(name: "format", value: "metadata")]
            items += wanted.map { URLQueryItem(name: "metadataHeaders", value: $0) }
            let m = try await api("GET", "messages/\(id)", query: items)
            var h = MIMEHeaders()
            for field in ((m["payload"] as? [String: Any])?["headers"] as? [[String: Any]]) ?? [] {
                h.fields.append(HeaderField(name: field["name"] as? String ?? "", value: field["value"] as? String ?? ""))
            }
            let labels = m["labelIds"] as? [String] ?? []
            let millis = Double(m["internalDate"] as? String ?? "") ?? 0
            return MessageSummary(
                accountID: account.id, folderID: folder.id, remoteID: id, remoteKey: "gmail|\(account.email)|\(id)",
                messageID: (h["Message-ID"] ?? "").trimmingCharacters(in: .whitespaces),
                subject: MIMECoding.decodeEncodedWords(h["Subject"] ?? ""),
                from: MIMECoding.parseAddresses(h["From"]).first ?? MailAddress(email: ""),
                to: MIMECoding.parseAddresses(h["To"]), cc: MIMECoding.parseAddresses(h["Cc"]),
                date: millis > 0 ? Date(timeIntervalSince1970: millis / 1000) : (MIMECoding.parseDate(h["Date"]) ?? Date()),
                flags: Self.flags(labels: labels), snippet: MIMECoding.htmlToText(m["snippet"] as? String ?? ""),
                hasAttachments: (h["Content-Type"] ?? "").lowercased().hasPrefix("multipart/mixed"),
                size: m["sizeEstimate"] as? Int ?? 0,
                isBulk: !Self.bulkLabels.isDisjoint(with: labels) || h["List-Unsubscribe"] != nil)
        }
        return summaries.sorted { $0.date > $1.date }
    }

    public func listRefs(folder: MailFolder, query: FetchQuery) async throws -> [MessageRef] {
        try await listIDs(folder: folder, query: query).map { MessageRef(remoteID: $0, remoteKey: "gmail|\(account.email)|\($0)") }
    }

    public func fetchStates(folder: MailFolder, remoteIDs: [String]) async throws -> [String: MessageState] {
        let states = try await parallel(remoteIDs) { [self] id -> (String, MessageState) in
            let m = try await api("GET", "messages/\(id)", query: [.init(name: "format", value: "minimal"), .init(name: "fields", value: "id,labelIds,sizeEstimate")])
            return (id, MessageState(flags: Self.flags(labels: m["labelIds"] as? [String] ?? []), size: m["sizeEstimate"] as? Int ?? 0))
        }
        return Dictionary(states, uniquingKeysWith: { a, _ in a })
    }

    public func fetchRaw(folder: MailFolder, remoteID: String) async throws -> Data {
        let m = try await api("GET", "messages/\(remoteID)", query: [.init(name: "format", value: "raw"), .init(name: "fields", value: "raw")])
        guard let raw = (m["raw"] as? String).flatMap(base64URLDecode) else { throw MailError("Gmail non ha restituito il messaggio.") }
        return raw
    }

    public func existingMessageIDs(folder: MailFolder, among: Set<String>) async throws -> Set<String> {
        let found = try await parallel(Array(among)) { [self] mid -> String? in
            let bare = mid.trimmingCharacters(in: CharacterSet(charactersIn: "<> "))
            guard !bare.isEmpty else { return nil }
            let page = try await api("GET", "messages", query: [.init(name: "q", value: "rfc822msgid:\(bare)"),
                                                                 .init(name: "maxResults", value: "1"), .init(name: "includeSpamTrash", value: "true")])
            return ((page["messages"] as? [[String: Any]]) ?? []).isEmpty ? nil : mid
        }
        return Set(found.compactMap { $0 })
    }

    // MARK: Modifiche

    private func modify(_ ids: [String], add: [String], remove: [String]) async throws {
        guard !ids.isEmpty, !(add.isEmpty && remove.isEmpty) else { return }
        for chunk in ids.chunked(500) {
            _ = try await api("POST", "messages/batchModify", json: ["ids": chunk, "addLabelIds": add, "removeLabelIds": remove])
        }
    }

    public func setFlags(folder: MailFolder, remoteIDs: [String], add: MessageFlags, remove: MessageFlags) async throws {
        var plus: [String] = [], minus: [String] = []
        if add.contains(.seen) { minus.append("UNREAD") }
        if remove.contains(.seen) { plus.append("UNREAD") }
        if add.contains(.flagged) { plus.append("STARRED") }
        if remove.contains(.flagged) { minus.append("STARRED") }
        try await modify(remoteIDs, add: plus, remove: minus)
    }

    public func move(folder: MailFolder, remoteIDs: [String], to: MailFolder) async throws {
        if to.role == .trash { return try await trash(folder: folder, remoteIDs: remoteIDs) }
        try await modify(remoteIDs, add: to.path == Self.allPath ? [] : [to.path], remove: folder.path == Self.allPath ? [] : [folder.path])
    }

    public func trash(folder: MailFolder, remoteIDs: [String]) async throws {
        if folder.role == .trash {
            for chunk in remoteIDs.chunked(500) { _ = try await api("POST", "messages/batchDelete", json: ["ids": chunk]) }
            return
        }
        _ = try await parallel(remoteIDs) { [self] id in try await api("POST", "messages/\(id)/trash").isEmpty }
    }

    public func archive(folder: MailFolder, remoteIDs: [String]) async throws {
        try await modify(remoteIDs, add: [], remove: ["INBOX"])
    }

    public func append(raw: Data, to: MailFolder, flags: MessageFlags, date: Date?) async throws {
        var labels: [String] = to.path == Self.allPath ? [] : [to.path]
        if !flags.contains(.seen) { labels.append("UNREAD") }
        if flags.contains(.flagged) { labels.append("STARRED") }
        let source = [URLQueryItem(name: "internalDateSource", value: "dateHeader")]
        if raw.count < 3_000_000 {
            _ = try await api("POST", "messages", query: source, json: ["raw": base64URL(raw), "labelIds": labels])
        } else {
            let created = try await api("POST", "messages", query: source + [.init(name: "uploadType", value: "media")], rawBody: raw, upload: true)
            if let id = created["id"] as? String { try await modify([id], add: labels, remove: flags.contains(.seen) ? ["UNREAD"] : []) }
        }
    }

    public func createFolder(named: String) async throws -> MailFolder {
        let l = try await api("POST", "labels", json: ["name": named, "labelListVisibility": "labelShow", "messageListVisibility": "show"])
        guard let id = l["id"] as? String else { throw MailError("Gmail non ha creato l'etichetta.") }
        return MailFolder(accountID: account.id, path: id, name: named, role: .other)
    }

    public func send(raw: Data, from: String, recipients: [String], deliveryReceipt: Bool) async throws -> Bool {
        if raw.count < 3_000_000 {
            _ = try await api("POST", "messages/send", json: ["raw": base64URL(raw)])
        } else {
            _ = try await api("POST", "messages/send", query: [.init(name: "uploadType", value: "media")], rawBody: raw, upload: true)
        }
        // L'API Gmail non offre le ricevute di consegna.
        return !deliveryReceipt
    }
}
