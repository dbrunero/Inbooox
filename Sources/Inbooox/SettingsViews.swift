import SwiftUI
import UniformTypeIdentifiers
import AppKit
import InboooxCore

struct SettingsView: View {
    var body: some View {
        TabView {
            AccountsSettings().tabItem { Label("Account", systemImage: "person.crop.circle") }
            SignaturesSettings().tabItem { Label("Firme", systemImage: "signature") }
            ComposingSettings().tabItem { Label("Composizione", systemImage: "square.and.pencil") }
            AppearanceSettings().tabItem { Label("Aspetto", systemImage: "paintpalette") }
            RulesSettings().tabItem { Label("Regole", systemImage: "arrow.triangle.branch") }
            GeneralSettings().tabItem { Label("Generali", systemImage: "gearshape") }
        }
        .frame(width: 700, height: 500)
        .safeAreaInset(edge: .bottom, spacing: 0) {
            Text("Made with ❤️ by Dieghino · versione \(Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "sviluppo")")
                .font(.caption2).foregroundStyle(.tertiary)
                .frame(maxWidth: .infinity).padding(.vertical, 6)
        }
    }
}

struct AccountsSettings: View {
    @Environment(AppModel.self) private var model
    @State private var editing: Account?
    @State private var adding = false
    @State private var removing: Account?

    private func kindLabel(_ a: Account) -> String {
        switch a.kind {
        case .imap: return "IMAP · \(a.imapHost)"
        case .gmail: return "Gmail (API Google)"
        case .demo: return "Account dimostrativo, solo su questo Mac"
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if model.accounts.isEmpty {
                Text("Nessun account configurato.").foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List {
                    ForEach(model.accounts) { a in
                        HStack(spacing: 10) {
                            Circle().fill(Theme.color(a.colorIndex)).frame(width: 10, height: 10)
                            VStack(alignment: .leading, spacing: 1) {
                                Text(a.name).font(.system(size: 13, weight: .semibold))
                                Text("\(a.email) — \(kindLabel(a))").font(.caption).foregroundStyle(.secondary).lineLimit(1)
                            }
                            Spacer()
                            if a.kind != .demo { Button("Modifica…") { editing = a } }
                            Button("Rimuovi", role: .destructive) { removing = a }
                        }
                        .padding(.vertical, 3)
                    }
                }
                .listStyle(.bordered)
            }
            HStack {
                Button("Aggiungi account…") { adding = true }.prominent()
                Button("Aggiungi account demo") { model.addDemoAccount() }
                Spacer()
            }
        }
        .padding(18)
        .sheet(item: $editing) { AccountEditor(existing: $0) }
        .sheet(isPresented: $adding) { AccountEditor(existing: nil) }
        .confirmationDialog("Rimuovere l'account \(removing?.name ?? "")?", isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } })) {
            Button("Rimuovi da Inbooox", role: .destructive) { if let a = removing { model.remove(account: a) }; removing = nil }
        } message: {
            Text("La posta resta sul server e i backup già fatti restano nell'archivio. Vengono rimossi solo i dati locali e la password salvata.")
        }
    }
}

struct GeneralSettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        Form {
            Section("Privacy") {
                Toggle("Blocca le immagini remote nei messaggi", isOn: $model.blockRemoteImages)
                Text("Molte newsletter usano immagini invisibili per sapere quando apri un messaggio. Puoi sempre mostrarle caso per caso.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Dati") {
                LabeledContent("Archivio locale") { Text(model.home.path.replacingOccurrences(of: NSHomeDirectory(), with: "~")).foregroundStyle(.secondary) }
                LabeledContent("Cartella dei backup") { Text(model.backupRoot.path.replacingOccurrences(of: NSHomeDirectory(), with: "~")).foregroundStyle(.secondary) }
                Text("Le password e i token di accesso sono conservati nel Portachiavi di macOS.").font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }
}

// MARK: - Aggiunta e modifica di un account

private struct ServerPreset: Identifiable, Hashable {
    var id: String { name }
    var name: String
    var imapHost = ""
    var smtpHost = ""
    var smtpPort = 465
    var smtpSecurity = ConnectionSecurity.tls
    var hint = ""

    static let all: [ServerPreset] = [
        ServerPreset(name: "Gmail", imapHost: "imap.gmail.com", smtpHost: "smtp.gmail.com",
                     hint: "Serve una \"password per le app\": Account Google › Sicurezza › Verifica in due passaggi › Password per le app."),
        ServerPreset(name: "iCloud", imapHost: "imap.mail.me.com", smtpHost: "smtp.mail.me.com", smtpPort: 587, smtpSecurity: .starttls,
                     hint: "Serve una password specifica per le app, da creare su account.apple.com › Accesso e sicurezza."),
        ServerPreset(name: "Yahoo", imapHost: "imap.mail.yahoo.com", smtpHost: "smtp.mail.yahoo.com",
                     hint: "Serve una password per le app, da generare nelle impostazioni di sicurezza dell'account Yahoo."),
        ServerPreset(name: "Libero", imapHost: "imapmail.libero.it", smtpHost: "smtp.libero.it"),
        ServerPreset(name: "Aruba", imapHost: "imaps.aruba.it", smtpHost: "smtps.aruba.it"),
        ServerPreset(name: "Altro provider"),
    ]
}

struct AccountEditor: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let existing: Account?
    @State private var account = Account(kind: .imap, name: "", email: "")
    @State private var preset = ServerPreset.all[0]
    @State private var password = ""
    @State private var clientSecret = ""
    @State private var gmailLinked = false
    @State private var busy = false
    @State private var status: (text: String, ok: Bool)?

    private var canSave: Bool {
        guard account.email.contains("@") else { return false }
        if account.kind == .gmail { return gmailLinked }
        return !account.imapHost.isEmpty && !account.smtpHost.isEmpty && (existing != nil || !password.isEmpty)
    }

    private func apply(_ p: ServerPreset) {
        guard !p.imapHost.isEmpty else { return }
        account.imapHost = p.imapHost; account.imapPort = 993; account.imapSecurity = .tls
        account.smtpHost = p.smtpHost; account.smtpPort = p.smtpPort; account.smtpSecurity = p.smtpSecurity
    }

    private func verify() {
        busy = true
        status = nil
        let typed = password
        let draft = account
        let provider = IMAPProvider(account: draft, password: { typed.isEmpty ? Keychain.get(Keychain.passwordKey(draft.id)) : typed })
        Task {
            do {
                let folders = try await provider.listFolders()
                status = ("Connessione riuscita: trovate \(folders.count) cartelle.", true)
            } catch {
                status = (error.localizedDescription, false)
            }
            busy = false
        }
    }

    private func linkGoogle() {
        busy = true
        status = ("Completa l'accesso nel browser…", true)
        let draft = account
        let secret = clientSecret
        Task {
            do {
                let refresh = try await GoogleOAuth.authorize(clientID: draft.gmailClientID.trimmingCharacters(in: .whitespaces), clientSecret: secret,
                                                              emailHint: draft.email) { url in NSWorkspace.shared.open(url) }
                Keychain.set(refresh, for: Keychain.gmailRefreshKey(draft.id))
                Keychain.set(secret, for: Keychain.gmailSecretKey(draft.id))
                gmailLinked = true
                status = ("Account Google collegato.", true)
                NSApp.activate(ignoringOtherApps: true)
            } catch {
                status = (error.localizedDescription, false)
            }
            busy = false
        }
    }

    private func save() {
        var a = account
        a.gmailClientID = a.gmailClientID.trimmingCharacters(in: .whitespaces)
        if a.name.trimmingCharacters(in: .whitespaces).isEmpty { a.name = a.email }
        if a.kind == .imap, !password.isEmpty { Keychain.set(password, for: Keychain.passwordKey(a.id)) }
        if existing == nil { a.colorIndex = model.accounts.count }
        model.save(account: a)
        dismiss()
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(existing == nil ? "Aggiungi account" : "Modifica account").font(.title2.weight(.semibold))
            if existing == nil {
                Picker("Tipo", selection: $account.kind) {
                    Text("IMAP / SMTP").tag(AccountKind.imap)
                    Text("Gmail (API Google)").tag(AccountKind.gmail)
                }
                .pickerStyle(.segmented).labelsHidden()
            }
            Form {
                Section {
                    TextField("Email", text: $account.email)
                    TextField("Il tuo nome", text: $account.displayName, prompt: Text("Come compari ai destinatari"))
                    TextField("Nome dell'account", text: $account.name, prompt: Text("Es. Lavoro"))
                }
                if account.kind == .imap { imapFields } else { gmailFields }
                Section("Firma") {
                    Text("Le firme di ogni casella, e quella predefinita, si gestiscono in Impostazioni › Firme.")
                        .font(.callout).foregroundStyle(.secondary)
                }
            }
            .formStyle(.grouped)
            if let status {
                Label(status.text, systemImage: status.ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                    .foregroundStyle(status.ok ? Color.green : Color.red).font(.callout).fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                if busy { ProgressView().controlSize(.small) }
                Spacer()
                Button("Annulla") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Salva") { save() }.prominent().keyboardShortcut(.defaultAction).disabled(!canSave || busy)
            }
        }
        .padding(20).frame(width: 560, height: 640)
        .onAppear {
            if let existing {
                account = existing
                preset = ServerPreset.all.first { $0.imapHost == existing.imapHost } ?? ServerPreset.all.last!
                gmailLinked = Keychain.get(Keychain.gmailRefreshKey(existing.id)) != nil
                clientSecret = Keychain.get(Keychain.gmailSecretKey(existing.id)) ?? ""
            } else {
                apply(preset)
            }
        }
    }

    @ViewBuilder
    private var imapFields: some View {
        Section("Server") {
            Picker("Provider", selection: $preset) { ForEach(ServerPreset.all) { Text($0.name).tag($0) } }
                .onChange(of: preset) { _, p in apply(p) }
            if !preset.hint.isEmpty { Text(preset.hint).font(.caption).foregroundStyle(.secondary) }
            SecureField("Password", text: $password, prompt: Text(existing == nil ? "Password o password per le app" : "Lascia vuoto per non cambiarla"))
            TextField("Nome utente", text: $account.username, prompt: Text("Se diverso dall'email"))
            HStack {
                TextField("Server IMAP", text: $account.imapHost)
                TextField("Porta", value: $account.imapPort, format: .number.grouping(.never)).frame(width: 90).labelsHidden()
                securityPicker($account.imapSecurity)
            }
            HStack {
                TextField("Server SMTP", text: $account.smtpHost)
                TextField("Porta", value: $account.smtpPort, format: .number.grouping(.never)).frame(width: 90).labelsHidden()
                securityPicker($account.smtpSecurity)
            }
            Button("Verifica connessione") { verify() }.disabled(busy || account.imapHost.isEmpty || (password.isEmpty && existing == nil))
        }
    }

    private func securityPicker(_ binding: Binding<ConnectionSecurity>) -> some View {
        Picker("Sicurezza", selection: binding) {
            Text("TLS").tag(ConnectionSecurity.tls)
            Text("STARTTLS").tag(ConnectionSecurity.starttls)
        }
        .labelsHidden().frame(width: 110)
    }

    @ViewBuilder
    private var gmailFields: some View {
        Section("Credenziali Google") {
            Text("Per usare l'API Gmail serve un tuo client OAuth: su console.cloud.google.com crea un progetto, abilita \"Gmail API\", configura la schermata di consenso aggiungendoti come utente di test, poi crea credenziali di tipo \"App desktop\" e copia qui ID client e segreto.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            TextField("ID client", text: $account.gmailClientID, prompt: Text("…apps.googleusercontent.com"))
            SecureField("Segreto client", text: $clientSecret)
            HStack {
                Button(gmailLinked ? "Ricollega a Google" : "Collega a Google") { linkGoogle() }
                    .disabled(busy || account.gmailClientID.isEmpty || !account.email.contains("@"))
                if gmailLinked { Label("Collegato", systemImage: "checkmark.seal.fill").foregroundStyle(.green).font(.callout) }
            }
        }
    }
}

// MARK: - Aspetto

struct AppearanceSettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let custom = Binding<Color>(get: { Color(nsColor: NSColor(hex: model.accentHex) ?? .systemTeal) },
                                    set: { model.accentHex = NSColor($0).hexString })
        Form {
            Section("Colore principale") {
                HStack(spacing: 12) {
                    ForEach(Theme.presets, id: \.hex) { preset in
                        let selected = model.accentHex.uppercased() == preset.hex
                        Button { model.accentHex = preset.hex } label: {
                            VStack(spacing: 5) {
                                Circle().fill(Color(nsColor: NSColor(hex: preset.hex) ?? .gray)).frame(width: 30, height: 30)
                                    .overlay(Image(systemName: "checkmark").font(.system(size: 12, weight: .bold)).foregroundStyle(.white).opacity(selected ? 1 : 0))
                                    .overlay(Circle().strokeBorder(Color.primary.opacity(selected ? 0.55 : 0), lineWidth: 2).padding(-4))
                                Text(preset.name).font(.caption).foregroundStyle(selected ? Color.primary : Color.secondary)
                            }
                            .frame(minWidth: 50)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .accessibilityLabel("Colore \(preset.name)")
                        .accessibilityAddTraits(selected ? .isSelected : [])
                    }
                }
                .padding(.vertical, 4)
                ColorPicker("Colore personalizzato", selection: custom, supportsOpacity: false)
                Text("In tema scuro il colore viene schiarito automaticamente, così testi e icone restano leggibili.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Anteprima") {
                HStack(spacing: 14) {
                    LogoMark(size: 12)
                    Circle().fill(Theme.accent).frame(width: 8, height: 8)
                    Text("Messaggio non letto").font(.system(size: 13, weight: .bold))
                    Text("09:41").font(.caption).foregroundStyle(Theme.accent)
                    Spacer()
                    Button("Pulsante principale") {}.prominent()
                }
                .padding(.vertical, 4)
            }
            Section("Tema") {
                Text("Inbooox segue il tema chiaro o scuro di macOS, anche nel corpo dei messaggi. Le email impaginate con sfondi propri restano su fondo chiaro per non alterarne i colori.")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
        .id(model.accentHex)
    }
}

// MARK: - Regole

struct RulesSettings: View {
    @Environment(AppModel.self) private var model
    @State private var editing: MailRule?

    private func describe(_ r: MailRule) -> String {
        let field = ["from": "il mittente", "to": "il destinatario", "subject": "l'oggetto"][r.field.rawValue] ?? ""
        let action: String
        switch r.action {
        case .move: action = "sposta in \"\(IMAPUTF7.decode(r.folderPath))\""
        case .space: action = "salva nello spazio \"\(model.spaces.first { $0.id == r.spaceID }?.name ?? "?")\""
        case .markRead: action = "segna come letto"
        case .flag: action = "contrassegna"
        }
        return "Se \(field) contiene \"\(r.contains)\", \(action)"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Le regole si applicano ai nuovi messaggi in arrivo, quando Inbooox controlla la posta. Vale la prima che corrisponde.")
                .font(.callout).foregroundStyle(.secondary)
            if model.rules.isEmpty {
                ContentUnavailableView("Nessuna regola", systemImage: "arrow.triangle.branch",
                                       description: Text("Es. \"Se il mittente contiene banca, sposta in Documenti\"."))
            } else {
                List {
                    ForEach(model.rules) { r in
                        HStack(spacing: 10) {
                            Toggle("Attiva", isOn: Binding(get: { r.enabled }, set: { var c = r; c.enabled = $0; model.save(rule: c) })).labelsHidden()
                            VStack(alignment: .leading, spacing: 1) {
                                Text(describe(r)).font(.system(size: 13)).lineLimit(2)
                                Text(r.accountID.isEmpty ? "Tutti gli account" : (model.account(r.accountID)?.name ?? "Account rimosso")).font(.caption).foregroundStyle(.secondary)
                            }
                            Spacer()
                            Button("Modifica…") { editing = r }
                            Button("Elimina", role: .destructive) { model.delete(rule: r) }
                        }
                        .padding(.vertical, 3)
                    }
                }
                .listStyle(.bordered)
            }
            Button("Nuova regola…") { editing = MailRule(accountID: model.accounts.first?.id ?? "") }.prominent().disabled(model.accounts.isEmpty)
        }
        .padding(18)
        .sheet(item: $editing) { RuleEditor(rule: $0) }
    }
}

struct RuleEditor: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State var rule: MailRule

    private var valid: Bool {
        guard !rule.contains.trimmingCharacters(in: .whitespaces).isEmpty else { return false }
        if rule.action == .move { return !rule.folderPath.isEmpty && !rule.accountID.isEmpty }
        if rule.action == .space { return !rule.spaceID.isEmpty }
        return true
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Regola").font(.title2.weight(.semibold))
            Form {
                Section("Quando arriva un messaggio") {
                    Picker("Account", selection: $rule.accountID) {
                        Text("Tutti gli account").tag("")
                        ForEach(model.accounts) { Text($0.name).tag($0.id) }
                    }
                    Picker("Se", selection: $rule.field) {
                        Text("il mittente").tag(MailRule.Field.from)
                        Text("il destinatario").tag(MailRule.Field.to)
                        Text("l'oggetto").tag(MailRule.Field.subject)
                    }
                    TextField("contiene", text: $rule.contains, prompt: Text("es. fatture@ oppure newsletter"))
                }
                Section("Allora") {
                    Picker("Azione", selection: $rule.action) {
                        Text("Sposta in una cartella").tag(MailRule.Action.move)
                        Text("Salva una copia in uno spazio").tag(MailRule.Action.space)
                        Text("Segna come letto").tag(MailRule.Action.markRead)
                        Text("Contrassegna").tag(MailRule.Action.flag)
                    }
                    if rule.action == .move {
                        if rule.accountID.isEmpty {
                            Text("Per spostare in una cartella scegli un account specifico.").font(.caption).foregroundStyle(.secondary)
                        } else {
                            Picker("Cartella", selection: $rule.folderPath) {
                                Text("Scegli…").tag("")
                                ForEach(model.folders(of: rule.accountID).filter { $0.role != .inbox }) { Text($0.name).tag($0.path) }
                            }
                        }
                    }
                    if rule.action == .space {
                        if model.spaces.isEmpty {
                            Text("Crea prima uno spazio dalla barra laterale della posta.").font(.caption).foregroundStyle(.secondary)
                        } else {
                            Picker("Spazio", selection: $rule.spaceID) {
                                Text("Scegli…").tag("")
                                ForEach(model.spaces) { Text($0.name).tag($0.id) }
                            }
                        }
                    }
                }
            }
            .formStyle(.grouped)
            HStack {
                Spacer()
                Button("Annulla") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Salva") { model.save(rule: rule); dismiss() }.prominent().keyboardShortcut(.defaultAction).disabled(!valid)
            }
        }
        .padding(20).frame(width: 500, height: 470)
        .onChange(of: rule.accountID) { _, _ in rule.folderPath = "" }
    }
}

// MARK: - Firme

struct SignaturesSettings: View {
    @Environment(AppModel.self) private var model
    @State private var accountID: String?
    @State private var signatureID: String?
    @State private var name = ""
    @State private var text = ""
    @State private var isHTML = false
    /// Il codice HTML con le immagini sostituite da segnaposto (vedi `images`).
    @State private var html = ""
    @State private var images: [String: String] = [:]
    @State private var confirmDelete = false
    @State private var imageError: String?

    private var selected: MailSignature? { model.signatures.first { $0.id == signatureID } }

    private func load(_ sig: MailSignature?) {
        name = sig?.name ?? ""
        text = sig?.text ?? ""
        isHTML = sig?.isHTML ?? false
        (html, images) = HTMLMail.collapseImages(sig?.html ?? "")
    }

    private var fullHTML: String { HTMLMail.expandImages(html, images) }

    /// La firma con le modifiche in corso.
    private func edited(_ sig: MailSignature) -> MailSignature {
        var s = sig
        s.name = name.trimmingCharacters(in: .whitespaces).isEmpty ? "Firma" : name
        if isHTML, !html.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            s.html = fullHTML
            s.text = HTMLMail.toPlain(s.html).trimmingCharacters(in: .whitespacesAndNewlines)
        } else {
            s.html = ""
            s.text = isHTML ? "" : text
        }
        return s
    }

    private func commit() { commit(selected) }

    private func commit(_ sig: MailSignature?) {
        guard let sig else { return }
        let s = edited(sig)
        if s != sig { model.save(signature: s) }
    }

    private var formatBinding: Binding<Bool> {
        Binding(get: { isHTML }, set: { on in
            guard on != isHTML else { return }
            if on { html = HTMLMail.escape(text); images = [:] }
            else { text = HTMLMail.toPlain(fullHTML).trimmingCharacters(in: .whitespacesAndNewlines) }
            isHTML = on
        })
    }

    private func insertImage() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.allowedContentTypes = [.png, .jpeg, .gif, .webP]
        panel.message = "Scegli l'immagine della firma, per esempio il logo"
        guard panel.runModal() == .OK, let url = panel.url, let data = try? Data(contentsOf: url) else { return }
        guard data.count <= HTMLMail.maxImageBytes else {
            imageError = "L'immagine è troppo grande (\(formatBytes(data.count))): il massimo è \(formatBytes(HTMLMail.maxImageBytes)). Usane una più piccola."
            return
        }
        if !isHTML { formatBinding.wrappedValue = true }
        let uri = HTMLMail.dataURI(data: data, mimeType: UTType(filenameExtension: url.pathExtension)?.preferredMIMEType ?? "image/png")
        let token = HTMLMail.token(for: uri)
        images[token] = uri
        let tag = HTMLMail.imageTag(source: token)
            .replacingOccurrences(of: "max-width:100%", with: "max-width:240px")
        html += (html.isEmpty ? "" : "<br>\n") + tag
    }

    var body: some View {
        if model.accounts.isEmpty {
            ContentUnavailableView("Nessuna casella", systemImage: "signature", description: Text("Aggiungi un account per creare le sue firme."))
        } else {
            HStack(spacing: 0) {
                List(selection: $accountID) {
                    Section("Caselle") {
                        ForEach(model.accounts) { a in
                            VStack(alignment: .leading, spacing: 1) {
                                Text(a.name).lineLimit(1)
                                Text(model.defaultSignature(for: a.id)?.name ?? "Nessuna firma")
                                    .font(.caption).foregroundStyle(.secondary).lineLimit(1)
                            }
                            .tag(a.id)
                        }
                    }
                }
                .listStyle(.sidebar)
                .frame(width: 190)
                Divider()
                if let accountID, let account = model.account(accountID) {
                    editor(for: account)
                } else {
                    Text("Scegli una casella").foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
            .onAppear {
                if accountID == nil { accountID = model.accounts.first?.id }
            }
            .onChange(of: accountID) { _, id in
                commit()
                signatureID = id.flatMap { model.defaultSignature(for: $0)?.id ?? model.signatures(of: $0).first?.id }
            }
            .onChange(of: signatureID) { old, new in
                if let old { commit(model.signatures.first { $0.id == old }) }
                load(model.signatures.first { $0.id == new })
            }
            .onDisappear { commit() }
        }
    }

    @ViewBuilder
    private func editor(for account: Account) -> some View {
        let list = model.signatures(of: account.id)
        VStack(alignment: .leading, spacing: 12) {
            Picker("Firma predefinita per \(account.name)", selection: Binding(
                get: { model.defaultSignatureIDs[account.id] ?? "" },
                set: { model.setDefaultSignature(accountID: account.id, signatureID: $0.isEmpty ? nil : $0) })) {
                Text("Nessuna").tag("")
                if !list.isEmpty { Divider() }
                ForEach(list) { Text($0.name).tag($0.id) }
            }
            Text("Viene inserita da sola in ogni nuovo messaggio, risposta e inoltro inviati da \(account.email). Puoi cambiarla messaggio per messaggio.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            HStack(alignment: .top, spacing: 12) {
                VStack(spacing: 0) {
                    List(selection: $signatureID) {
                        ForEach(list) { sig in
                            HStack {
                                Text(sig.name).lineLimit(1)
                                Spacer()
                                if model.defaultSignatureIDs[account.id] == sig.id {
                                    Image(systemName: "checkmark").font(.caption.weight(.semibold)).foregroundStyle(.secondary)
                                        .accessibilityLabel("Predefinita")
                                }
                            }
                            .tag(sig.id)
                        }
                    }
                    .listStyle(.bordered)
                    HStack(spacing: 0) {
                        Button { commit(); signatureID = model.addSignature(to: account.id).id } label: {
                            Image(systemName: "plus").frame(width: 24, height: 20)
                        }
                        .help("Nuova firma").accessibilityLabel("Nuova firma")
                        Button { confirmDelete = true } label: { Image(systemName: "minus").frame(width: 24, height: 20) }
                            .help("Elimina firma").accessibilityLabel("Elimina firma").disabled(selected == nil)
                        Spacer()
                    }
                    .buttonStyle(.borderless)
                    .padding(.top, 4)
                }
                .frame(width: 170)
                VStack(alignment: .leading, spacing: 8) {
                    if selected != nil {
                        HStack {
                            TextField("Nome", text: $name).textFieldStyle(.roundedBorder).onSubmit { commit() }
                            Picker("Formato", selection: formatBinding) {
                                Text("Testo").tag(false)
                                Text("HTML").tag(true)
                            }
                            .pickerStyle(.segmented).labelsHidden().fixedSize()
                            .help("Testo semplice, oppure HTML con formattazione e immagini")
                        }
                        TextEditor(text: isHTML ? $html : $text)
                            .font(isHTML ? .system(size: 12, design: .monospaced) : .body)
                            .scrollContentBackground(.hidden)
                            .padding(6)
                            .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 6))
                            .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(.separator))
                            .accessibilityLabel(isHTML ? "Codice HTML della firma" : "Testo della firma")
                        if isHTML {
                            Text("Anteprima").font(.caption.weight(.semibold)).foregroundStyle(.secondary)
                            HTMLView(html: HTMLView.prepare(fullHTML, attachments: [], blockRemote: false))
                                .frame(height: 110)
                                .clipShape(RoundedRectangle(cornerRadius: 6))
                                .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(.separator))
                        }
                        HStack {
                            Button { insertImage() } label: { Label("Inserisci immagine…", systemImage: "photo") }
                                .help("Aggiungi un'immagine alla firma, per esempio il logo (la firma passa in HTML)")
                            Spacer()
                            Button("Salva") { commit() }.disabled(selected.map { edited($0) == $0 } ?? true)
                        }
                        Text(isHTML ? "Nei messaggi in testo semplice la firma si vede come testo mentre scrivi, ma viene inviata con formattazione e immagini. Le modifiche vengono salvate automaticamente."
                                    : "Le modifiche vengono salvate automaticamente.")
                            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    } else {
                        VStack(spacing: 10) {
                            Text(list.isEmpty ? "Questa casella non ha ancora firme." : "Scegli una firma da modificare.").foregroundStyle(.secondary)
                            if list.isEmpty {
                                Button("Crea la prima firma") { signatureID = model.addSignature(to: account.id).id }.prominent()
                            }
                        }
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                    }
                }
            }
        }
        .padding(16)
        .confirmationDialog("Eliminare la firma \"\(selected?.name ?? "")\"?", isPresented: $confirmDelete) {
            Button("Elimina", role: .destructive) {
                if let sig = selected { model.delete(signature: sig); signatureID = model.signatures(of: account.id).first?.id }
            }
        } message: {
            Text("I messaggi già inviati non cambiano.")
        }
        .alert("Immagine non inserita", isPresented: Binding(get: { imageError != nil }, set: { if !$0 { imageError = nil } })) {
            Button("OK") {}
        } message: { Text(imageError ?? "") }
    }
}

// MARK: - Composizione

struct ComposingSettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        Form {
            Section {
                Toggle("Chiedi sempre la conferma di lettura", isOn: $model.alwaysReadReceipt)
                Toggle("Chiedi sempre la ricevuta di consegna", isOn: $model.alwaysDeliveryReceipt)
                Picker("Priorità predefinita", selection: $model.defaultPriority) {
                    ForEach(MailPriority.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                Toggle("Applica anche a risposte e inoltri", isOn: $model.defaultsApplyToReplies)
            } header: {
                Text("Per ogni nuovo messaggio")
            } footer: {
                Text("Sono valori di partenza: nella finestra del messaggio puoi sempre cambiarli dal menu Opzioni.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Da sapere") {
                Label("La conferma di lettura è una richiesta: il destinatario può rifiutarla e molti programmi di posta la ignorano.",
                      systemImage: "envelope.open")
                Label("La ricevuta di consegna funziona solo se il server di posta in uscita la supporta. Gmail non la offre: il messaggio parte comunque e Inbooox ti avvisa.",
                      systemImage: "checkmark.circle")
            }
            .font(.callout)
            .foregroundStyle(.secondary)
        }
        .formStyle(.grouped)
    }
}
