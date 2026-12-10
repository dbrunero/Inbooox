import SwiftUI
import AppKit
import UniformTypeIdentifiers
import InboooxCore

/// Campo destinatari con suggerimenti dai contatti.
struct AddressField: View {
    @Environment(AppModel.self) private var model
    let label: String
    @Binding var text: String
    @FocusState private var focused: Bool

    private var token: String {
        (text.components(separatedBy: ",").last ?? "").trimmingCharacters(in: .whitespaces)
    }

    private var suggestions: [Contact] {
        guard focused, token.count >= 2, !token.contains(">") else { return [] }
        return model.store.suggestContacts(token).filter { !$0.email.isEmpty && $0.email.lowercased() != token.lowercased() }
    }

    private func pick(_ c: Contact) {
        var parts = text.components(separatedBy: ",").map { $0.trimmingCharacters(in: .whitespaces) }
        parts.removeLast()
        parts.append(MailAddress(name: c.name, email: c.email).full)
        text = parts.joined(separator: ", ") + ", "
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 8) {
                Text(label).foregroundStyle(.secondary).frame(width: 58, alignment: .trailing)
                TextField("", text: $text).textFieldStyle(.plain).focused($focused)
            }
            if !suggestions.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 6) {
                        ForEach(suggestions) { c in
                            Button { pick(c) } label: {
                                HStack(spacing: 5) {
                                    Avatar(name: c.display, seed: c.email, size: 18)
                                    Text(c.name.isEmpty ? c.email : "\(c.name) · \(c.email)").font(.caption)
                                }
                                .padding(.horizontal, 7).padding(.vertical, 3)
                                .background(.quaternary.opacity(0.7), in: Capsule())
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(.leading, 66)
                }
            }
        }
        .padding(.vertical, 6)
    }
}

struct ComposeView: View {
    let draftID: UUID?
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var draft: ComposeDraft?
    @State private var showCopies = false
    @State private var busy = false
    @State private var error: String?

    var body: some View {
        Group {
            if draft != nil {
                editor
            } else {
                ContentUnavailableView("Bozza non più disponibile", systemImage: "square.and.pencil",
                                       description: Text("Chiudi questa finestra e crea un nuovo messaggio."))
            }
        }
        .frame(minWidth: 620, minHeight: 480)
        .onAppear {
            if draft == nil, let draftID, let d = model.drafts[draftID] {
                draft = d
                showCopies = !d.cc.isEmpty || !d.bcc.isEmpty
            }
        }
        .onDisappear { if let draftID { model.drafts[draftID] = nil } }
        .onChange(of: draft?.accountID) { old, new in accountChanged(from: old, to: new) }
    }

    private var signatureBinding: Binding<String> {
        Binding(get: { draft?.signatureID ?? "" },
                set: { id in
                    guard var d = draft else { return }
                    model.applySignature(id.isEmpty ? nil : id, to: &d)
                    draft = d
                })
    }

    /// Cambiando casella mittente si passa alla sua firma predefinita.
    private func accountChanged(from old: String?, to new: String?) {
        guard let old, let new, old != new, var d = draft else { return }
        model.applySignature(model.defaultSignatureIDs[new], to: &d)
        draft = d
    }

    private func binding<T>(_ path: WritableKeyPath<ComposeDraft, T>) -> Binding<T> {
        Binding(get: { draft![keyPath: path] }, set: { draft?[keyPath: path] = $0 })
    }

    private func attach() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK else { return }
        for url in panel.urls {
            guard let data = try? Data(contentsOf: url) else { continue }
            let type = UTType(filenameExtension: url.pathExtension)?.preferredMIMEType ?? "application/octet-stream"
            draft?.attachments.append(OutgoingAttachment(filename: url.lastPathComponent, mimeType: type, data: data))
        }
    }

    private var htmlBinding: Binding<Bool> {
        Binding(get: { draft?.isHTML ?? false },
                set: { on in
                    guard var d = draft else { return }
                    model.setHTML(on, in: &d)
                    draft = d
                })
    }

    private func insertImage() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.allowedContentTypes = [.png, .jpeg, .gif, .webP]
        panel.message = "Scegli un'immagine da inserire nel messaggio"
        guard panel.runModal() == .OK, let url = panel.url, var d = draft else { return }
        do {
            let data = try Data(contentsOf: url)
            let type = UTType(filenameExtension: url.pathExtension)?.preferredMIMEType ?? "image/png"
            try model.insertImage(data: data, mimeType: type, name: url.lastPathComponent, in: &d)
            draft = d
        } catch let e { error = e.localizedDescription }
    }

    private func run(_ action: @escaping (ComposeDraft) async throws -> Void) {
        guard let d = draft, !busy else { return }
        busy = true
        error = nil
        Task {
            do { try await action(d); dismiss() }
            catch let e { error = e.localizedDescription }
            busy = false
        }
    }

    private func optionTag(_ text: String, _ icon: String) -> some View {
        Label(text, systemImage: icon).font(.caption.weight(.medium)).foregroundStyle(Theme.accent)
            .padding(.horizontal, 8).padding(.vertical, 3).background(Theme.accent.opacity(0.12), in: Capsule())
    }

    private var editor: some View {
        VStack(spacing: 0) {
            VStack(spacing: 0) {
                HStack(spacing: 8) {
                    Text("Da").foregroundStyle(.secondary).frame(width: 58, alignment: .trailing)
                    Picker("Da", selection: binding(\.accountID)) {
                        ForEach(model.accounts) { a in Text("\(a.name) · \(a.email)").tag(a.id) }
                    }
                    .labelsHidden().fixedSize()
                    Spacer()
                    if let d = draft {
                        Text("Firma").foregroundStyle(.secondary)
                        Picker("Firma", selection: signatureBinding) {
                            Text("Nessuna").tag("")
                            let list = model.signatures(of: d.accountID)
                            if !list.isEmpty { Divider() }
                            ForEach(list) { Text($0.name).tag($0.id) }
                        }
                        .labelsHidden().fixedSize()
                        .help("Firma di questo messaggio. La predefinita di ogni casella si sceglie in Impostazioni › Firme.")
                    }
                    Button(showCopies ? "Nascondi Cc e Ccn" : "Cc e Ccn") { showCopies.toggle() }.buttonStyle(.link).font(.callout)
                }
                .padding(.vertical, 6)
                Divider()
                AddressField(label: "A", text: binding(\.to))
                Divider()
                if showCopies {
                    AddressField(label: "Cc", text: binding(\.cc))
                    Divider()
                    AddressField(label: "Ccn", text: binding(\.bcc))
                    Divider()
                }
                HStack(spacing: 8) {
                    Text("Oggetto").foregroundStyle(.secondary).frame(width: 58, alignment: .trailing)
                    TextField("", text: binding(\.subject)).textFieldStyle(.plain).font(.system(size: 13, weight: .medium))
                }
                .padding(.vertical, 8)
                Divider()
                if let d = draft, d.isHTML || d.priority != .normal || d.readReceipt || d.deliveryReceipt {
                    HStack(spacing: 6) {
                        if d.isHTML { optionTag("HTML", "chevron.left.forwardslash.chevron.right") }
                        if d.priority != .normal { optionTag(d.priority == .high ? "Priorità alta" : "Priorità bassa", d.priority == .high ? "exclamationmark.circle.fill" : "arrow.down.circle") }
                        if d.readReceipt { optionTag("Conferma di lettura", "envelope.open") }
                        if d.deliveryReceipt { optionTag("Ricevuta di consegna", "checkmark.circle") }
                        Spacer()
                    }
                    .padding(.vertical, 6).padding(.leading, 66)
                    Divider()
                }
            }
            .padding(.horizontal, 14)

            if draft?.isHTML == true {
                HSplitView {
                    TextEditor(text: binding(\.body))
                        .font(.system(size: 12, design: .monospaced)).scrollContentBackground(.hidden)
                        .padding(.horizontal, 12).padding(.top, 8)
                        .frame(minWidth: 260)
                        .accessibilityLabel("Codice HTML del messaggio")
                    VStack(alignment: .leading, spacing: 0) {
                        Text("Anteprima").font(.caption.weight(.semibold)).foregroundStyle(.secondary)
                            .padding(.horizontal, 14).padding(.vertical, 6)
                        Divider()
                        HTMLView(html: HTMLView.prepare(draft?.expandedHTML ?? "", attachments: [], blockRemote: false))
                    }
                    .frame(minWidth: 220)
                }
            } else {
                TextEditor(text: binding(\.body))
                    .font(.system(size: 14)).lineSpacing(3).scrollContentBackground(.hidden)
                    .padding(.horizontal, 12).padding(.top, 8)
                if let d = draft, let sig = model.signature(id: d.signatureID), sig.isHTML,
                   SignatureInsertion.locate(block: d.insertedSignature, in: d.body, quote: d.quote) != nil {
                    Divider()
                    HStack(alignment: .top, spacing: 10) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Firma \"\(sig.name)\"").font(.caption.weight(.semibold))
                            Text("Si invia con formattazione e immagini al posto del testo della firma.")
                                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                        }
                        .frame(width: 170, alignment: .leading)
                        HTMLView(html: HTMLView.prepare(sig.html, attachments: [], blockRemote: false))
                            .frame(height: 84)
                            .clipShape(RoundedRectangle(cornerRadius: 6))
                            .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(.separator))
                    }
                    .padding(.horizontal, 14).padding(.vertical, 8)
                }
            }

            if let attachments = draft?.attachments, !attachments.isEmpty {
                Divider()
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(Array(attachments.enumerated()), id: \.offset) { index, a in
                            HStack(spacing: 6) {
                                Button { AttachmentOpener.open(data: a.data, filename: a.filename, model: model) } label: {
                                    HStack(spacing: 6) {
                                        Image(systemName: "paperclip").foregroundStyle(Theme.accent)
                                        Text(a.filename).font(.callout).lineLimit(1)
                                        Text(formatBytes(a.data.count)).font(.caption2).foregroundStyle(.secondary)
                                    }
                                    .contentShape(Rectangle())
                                }
                                .buttonStyle(.plain)
                                .help("Apri l'anteprima con l'app predefinita")
                                Button { draft?.attachments.remove(at: index) } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary) }
                                    .buttonStyle(.plain).help("Rimuovi allegato")
                            }
                            .padding(.horizontal, 10).padding(.vertical, 5)
                            .background(.quaternary.opacity(0.6), in: RoundedRectangle(cornerRadius: 8))
                        }
                    }
                    .padding(.horizontal, 14).padding(.vertical, 8)
                }
            }
            if let error {
                Divider()
                Label(error, systemImage: "exclamationmark.triangle.fill").foregroundStyle(.red).font(.callout)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 14).padding(.vertical, 8)
            }
        }
        .background(.background)
        .navigationTitle(draft?.subject.isEmpty == false ? draft!.subject : "Nuovo messaggio")
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                Button { run { try await model.send($0) } } label: {
                    if busy { ProgressView().controlSize(.small) } else { Label("Invia", systemImage: "paperplane.fill").labelStyle(.titleAndIcon) }
                }
                .prominent()
                .keyboardShortcut(.return, modifiers: .command)
                .disabled(busy || (draft?.to.trimmingCharacters(in: .whitespaces).isEmpty ?? true))
                .help("Invia (⌘↩)")
            }
            ToolbarItemGroup {
                Button { attach() } label: { Label("Allega", systemImage: "paperclip") }.help("Allega file")
                Button { insertImage() } label: { Label("Immagine", systemImage: "photo") }
                    .help("Inserisci un'immagine nel testo (il messaggio passa in HTML)")
                Menu {
                    Toggle("Formato HTML", isOn: htmlBinding)
                    Divider()
                    Picker("Priorità", selection: binding(\.priority)) {
                        ForEach(MailPriority.allCases, id: \.self) { Text($0.title).tag($0) }
                    }
                    .pickerStyle(.inline)
                    Divider()
                    Toggle("Chiedi conferma di lettura", isOn: binding(\.readReceipt))
                    Toggle("Chiedi ricevuta di consegna", isOn: binding(\.deliveryReceipt))
                } label: { Label("Opzioni", systemImage: "slider.horizontal.3") }
                    .help("Formato, priorità e ricevute").accessibilityLabel("Opzioni: formato, priorità e ricevute")
                Button { run { try await model.saveDraft($0) } } label: { Label("Salva bozza", systemImage: "tray.and.arrow.down") }
                    .help("Salva nelle bozze").disabled(busy)
            }
        }
    }
}
