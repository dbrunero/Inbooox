import SwiftUI
import WebKit
import AppKit
import InboooxCore

/// Intestazione, allegati e corpo di un messaggio. Usata sia dalla posta sia dall'archivio di backup.
struct MessageContent: View {
    @Environment(AppModel.self) private var model
    let parsed: ParsedMessage
    var flagged = false
    @State private var showRemote = false

    private var hasRemoteContent: Bool {
        guard let html = parsed.htmlBody else { return false }
        return html.range(of: "src\\s*=\\s*[\"']?https?:", options: [.regularExpression, .caseInsensitive]) != nil
            || html.range(of: "url\\(\\s*[\"']?https?:", options: [.regularExpression, .caseInsensitive]) != nil
    }

    var body: some View {
        let blocking = model.blockRemoteImages && !showRemote
        VStack(alignment: .leading, spacing: 0) {
            header
            if hasRemoteContent && blocking {
                HStack(spacing: 8) {
                    Image(systemName: "eye.slash").foregroundStyle(.secondary)
                    Text("Le immagini remote sono bloccate per proteggere la tua privacy.").font(.callout)
                    Spacer()
                    Button("Mostra immagini") { showRemote = true }.controlSize(.small)
                }
                .padding(.horizontal, 12).padding(.vertical, 7)
                .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
                .padding(.horizontal, 12).padding(.bottom, 8)
            }
            let files = parsed.attachments.filter { !$0.isInline }
            if !files.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) { ForEach(files) { AttachmentChip(attachment: $0) } }
                        .padding(.horizontal, 12).padding(.bottom, 8)
                }
            }
            Group {
                if let html = parsed.htmlBody, !html.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    HTMLView(html: HTMLView.prepare(html, attachments: parsed.attachments, blockRemote: blocking)).id(model.accentHex)
                } else {
                    ScrollView {
                        Text(parsed.plainText.isEmpty ? "(messaggio vuoto)" : parsed.plainText)
                            .font(.system(size: 14)).lineSpacing(3).textSelection(.enabled)
                            .frame(maxWidth: 760, alignment: .leading)
                            .padding(20).frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Color(nsColor: .textBackgroundColor))
            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(.separator.opacity(0.6)))
            .padding(.horizontal, 12).padding(.bottom, 12)
        }
    }

    private var header: some View {
        HStack(alignment: .top, spacing: 12) {
            Avatar(name: parsed.from.display, seed: parsed.from.email, size: 40)
            VStack(alignment: .leading, spacing: 3) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text(parsed.from.display).font(.headline)
                    if !parsed.from.name.isEmpty { Text(parsed.from.email).font(.subheadline).foregroundStyle(.secondary) }
                    Spacer(minLength: 8)
                    if let date = parsed.date { Text(Format.long(date)).font(.subheadline).foregroundStyle(.secondary) }
                }
                .textSelection(.enabled)
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text(parsed.subject.isEmpty ? "(senza oggetto)" : parsed.subject).font(.body).textSelection(.enabled)
                    if flagged { Image(systemName: "flag.fill").font(.caption).foregroundStyle(.orange).accessibilityLabel("Contrassegnato") }
                    if parsed.priority != .normal {
                        Label(parsed.priority == .high ? "Priorità alta" : "Priorità bassa", systemImage: parsed.priority == .high ? "exclamationmark.circle.fill" : "arrow.down.circle")
                            .font(.caption.weight(.semibold)).foregroundStyle(parsed.priority == .high ? Color.red : Color.secondary)
                    }
                }
                if !parsed.to.isEmpty { recipients("A", parsed.to) }
                if !parsed.cc.isEmpty { recipients("Cc", parsed.cc) }
            }
        }
        .padding(.horizontal, 16).padding(.top, 14).padding(.bottom, 10)
    }

    private func recipients(_ label: String, _ list: [MailAddress]) -> some View {
        Text("\(label): " + list.map(\.display).joined(separator: ", "))
            .font(.subheadline).foregroundStyle(.secondary).lineLimit(2).textSelection(.enabled)
    }
}

struct MessageReader: View {
    @Environment(AppModel.self) private var model
    let opened: OpenedMessage
    var body: some View {
        VStack(spacing: 0) {
            if model.pendingReceipt {
                HStack(spacing: 8) {
                    Image(systemName: "envelope.open").foregroundStyle(Theme.accent)
                    Text("\(opened.parsed.from.display) ha chiesto una conferma di lettura.").font(.callout)
                    Spacer()
                    Button("Non inviare") { model.answerReceipt(send: false) }.controlSize(.small)
                    Button("Invia conferma") { model.answerReceipt(send: true) }.controlSize(.small).prominent()
                }
                .padding(.horizontal, 20).padding(.vertical, 7)
                .background(Theme.accent.opacity(0.10))
            }
            if let tracking = model.tracking(for: opened.parsed.messageID) { TrackingCard(tracking: tracking) }
            MessageContent(parsed: opened.parsed, flagged: opened.summary.flags.contains(.flagged))
        }
    }
}

struct AttachmentChip: View {
    @Environment(AppModel.self) private var model
    let attachment: MailAttachment

    private var isCalendar: Bool { attachment.mimeType == "text/calendar" || attachment.filename.lowercased().hasSuffix(".ics") }
    private var isContact: Bool { attachment.filename.lowercased().hasSuffix(".vcf") }

    private var icon: String {
        if isCalendar { return "calendar" }
        if attachment.mimeType.hasPrefix("image/") { return "photo" }
        if attachment.mimeType == "application/pdf" { return "doc.richtext" }
        return "doc"
    }

    private func open() { AttachmentOpener.open(data: attachment.data, filename: attachment.filename, model: model) }

    private func save() {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = attachment.filename
        if panel.runModal() == .OK, let url = panel.url {
            do { try attachment.data.write(to: url) } catch { model.report(error) }
        }
    }

    var body: some View {
        Menu {
            Button("Apri") { open() }
            Button("Salva con nome…") { save() }
            if isCalendar { Button("Aggiungi al calendario") { model.importEvents(from: attachment.data) } }
            if isContact { Button("Aggiungi ai contatti") { model.importContacts(from: attachment.data) } }
        } label: {
            HStack(spacing: 6) {
                Image(systemName: icon).foregroundStyle(Theme.accent)
                VStack(alignment: .leading, spacing: 0) {
                    Text(attachment.filename).font(.callout).lineLimit(1)
                    Text(formatBytes(attachment.data.count)).font(.caption2).foregroundStyle(.secondary)
                }
            }
            .padding(.horizontal, 10).padding(.vertical, 5)
            .background(.quaternary.opacity(0.6), in: RoundedRectangle(cornerRadius: 8))
        } primaryAction: {
            open()
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
    }
}

/// Mostra l'HTML di un messaggio: niente JavaScript, link aperti nel browser, contenuti remoti bloccabili.
struct HTMLView: NSViewRepresentable {
    let html: String

    static func prepare(_ html: String, attachments: [MailAttachment], blockRemote: Bool) -> String {
        var body = html
        for a in attachments {
            guard let cid = a.contentID, !cid.isEmpty else { continue }
            body = body.replacingOccurrences(of: "cid:" + cid, with: "data:\(a.mimeType);base64,\(a.data.base64EncodedString())")
        }
        let policy = blockRemote
            ? "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:\">"
            : "<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'\">"
        // Le email "impaginate" (con sfondi propri) restano su carta chiara; quelle semplici seguono il tema del sistema.
        let designed = body.range(of: "bgcolor\\s*=|background(-color)?\\s*:\\s*(?!transparent|none|inherit)", options: [.regularExpression, .caseInsensitive]) != nil
        let lightLink = NSColor(Theme.accentFill).hexString
        let darkLink = NSColor(Theme.accent).usingColorSpace(.sRGB).map { _ in NSColor(Theme.accentFill).readable(onDark: true).hexString } ?? lightLink
        let common = "body{font-family:-apple-system,sans-serif;font-size:14px;line-height:1.5;margin:18px 20px;word-wrap:break-word}img{max-width:100%;height:auto}blockquote{margin:0 0 0 8px;padding-left:10px;border-left:2px solid rgba(128,128,128,.4);opacity:.85}"
        let theme = designed
            ? ":root{color-scheme:light}html{background:#fff}body{color:#1d1d1f}a{color:\(lightLink)}"
            : ":root{color-scheme:light dark}html,body{background:transparent}body{color:CanvasText}a{color:\(lightLink)}"
                + "@media (prefers-color-scheme:dark){body *{color:inherit !important;background-color:transparent !important;border-color:rgba(128,128,128,.4) !important}a,a *{color:\(darkLink) !important}}"
        let style = "<style>\(common)\(theme)</style>"
        return "<!doctype html><html><head><meta charset=\"utf-8\">\(policy)\(style)</head><body>\(body)</body></html>"
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> WKWebView {
        let config = WKWebViewConfiguration()
        config.defaultWebpagePreferences.allowsContentJavaScript = false
        config.websiteDataStore = .nonPersistent()
        let view = WKWebView(frame: .zero, configuration: config)
        view.setValue(false, forKey: "drawsBackground")
        view.navigationDelegate = context.coordinator
        return view
    }

    func updateNSView(_ view: WKWebView, context: Context) {
        guard context.coordinator.loaded != html else { return }
        context.coordinator.loaded = html
        view.loadHTMLString(html, baseURL: nil)
    }

    final class Coordinator: NSObject, WKNavigationDelegate {
        var loaded: String?

        func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                     decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
            if navigationAction.navigationType == .linkActivated {
                if let url = navigationAction.request.url, ["http", "https", "mailto"].contains(url.scheme?.lowercased() ?? "") {
                    NSWorkspace.shared.open(url)
                }
                decisionHandler(.cancel)
            } else {
                decisionHandler(.allow)
            }
        }
    }
}

/// Apre un allegato con l'app predefinita per la sua estensione; se non ce n'è una, chiede con quale app aprirlo.
@MainActor
enum AttachmentOpener {
    static func open(data: Data, filename: String, model: AppModel) {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("Inbooox-allegati").appendingPathComponent(UUID().uuidString)
        let name = filename.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
        let url = dir.appendingPathComponent(name.isEmpty ? "allegato" : name)
        do {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            try data.write(to: url)
        } catch { model.report(error); return }
        if NSWorkspace.shared.urlForApplication(toOpen: url) != nil {
            NSWorkspace.shared.open(url)
            return
        }
        let ext = url.pathExtension.isEmpty ? "senza estensione" : ".\(url.pathExtension)"
        let alert = NSAlert()
        alert.messageText = "Nessuna app apre i file \(ext)"
        alert.informativeText = "Scegli con quale app aprire \"\(url.lastPathComponent)\"."
        alert.addButton(withTitle: "Scegli app…")
        alert.addButton(withTitle: "Annulla")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        let panel = NSOpenPanel()
        panel.directoryURL = URL(fileURLWithPath: "/Applications")
        panel.allowedContentTypes = [.application]
        panel.canChooseDirectories = false
        panel.prompt = "Apri"
        panel.message = "Scegli l'app con cui aprire \"\(url.lastPathComponent)\""
        guard panel.runModal() == .OK, let app = panel.url else { return }
        NSWorkspace.shared.open([url], withApplicationAt: app, configuration: NSWorkspace.OpenConfiguration()) { _, error in
            if let error { Task { @MainActor in model.report(error) } }
        }
    }
}
