import SwiftUI
import AppKit
import InboooxCore

extension NSColor {
    convenience init?(hex: String) {
        let h = hex.trimmingCharacters(in: CharacterSet(charactersIn: "# ")).lowercased()
        guard h.count == 6, let v = Int(h, radix: 16) else { return nil }
        self.init(srgbRed: CGFloat((v >> 16) & 0xFF) / 255, green: CGFloat((v >> 8) & 0xFF) / 255, blue: CGFloat(v & 0xFF) / 255, alpha: 1)
    }

    var hexString: String {
        let c = usingColorSpace(.sRGB) ?? self
        return String(format: "#%02X%02X%02X", Int(round(c.redComponent * 255)), Int(round(c.greenComponent * 255)), Int(round(c.blueComponent * 255)))
    }

    private var luminance: CGFloat {
        let c = usingColorSpace(.sRGB) ?? self
        func lin(_ v: CGFloat) -> CGFloat { v <= 0.03928 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4) }
        return 0.2126 * lin(c.redComponent) + 0.7152 * lin(c.greenComponent) + 0.0722 * lin(c.blueComponent)
    }

    /// Stessa tinta, luminosità corretta finché il contrasto con lo sfondo è almeno 4.5:1.
    func readable(onDark dark: Bool) -> NSColor {
        let c = usingColorSpace(.sRGB) ?? self
        var h: CGFloat = 0, s: CGFloat = 0, b: CGFloat = 0, a: CGFloat = 0
        c.getHue(&h, saturation: &s, brightness: &b, alpha: &a)
        let background: CGFloat = dark ? 0.03 : 1.0
        var result = c
        for _ in 0..<40 {
            let l = result.luminance
            let ratio = dark ? (l + 0.05) / (background + 0.05) : (background + 0.05) / (l + 0.05)
            if ratio >= 4.5 { break }
            if dark { b = min(1, b + 0.03); if b >= 1 { s = max(0, s - 0.04) } } else { b = max(0, b - 0.03) }
            result = NSColor(hue: h, saturation: s, brightness: b, alpha: 1)
        }
        return result
    }
}

enum Theme {
    /// Verde ottanio: il colore di Inbooox, personalizzabile dalle impostazioni.
    static let defaultAccentHex = "#0E7377"
    static let presets: [(name: String, hex: String)] = [
        ("Ottanio", "#0E7377"), ("Petrolio", "#1F5F8B"), ("Bosco", "#2F7D4F"), ("Prugna", "#7A4E9C"),
        ("Corallo", "#D2553A"), ("Senape", "#B5830F"), ("Grafite", "#56606B"),
    ]
    nonisolated(unsafe) private static var base = NSColor(hex: defaultAccentHex) ?? .systemTeal

    static func setAccent(hex: String) { base = NSColor(hex: hex) ?? base }

    /// In tema scuro il colore viene schiarito, così testo e icone restano leggibili (contrasto ≥ 4.5:1).
    static var accent: Color {
        let chosen = base
        return Color(nsColor: NSColor(name: nil) { appearance in
            let dark = appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            return chosen.readable(onDark: dark)
        })
    }

    /// Il colore scelto, senza adattamenti: per riempimenti con testo bianco sopra.
    static var accentFill: Color { Color(nsColor: base.readable(onDark: false)) }

    static let palette: [Color] = [
        Color(red: 0.05, green: 0.45, blue: 0.47),
        Color(red: 0.82, green: 0.36, blue: 0.24),
        Color(red: 0.36, green: 0.35, blue: 0.80),
        Color(red: 0.80, green: 0.58, blue: 0.10),
        Color(red: 0.25, green: 0.60, blue: 0.33),
        Color(red: 0.80, green: 0.30, blue: 0.55),
    ]

    static func color(_ index: Int) -> Color { palette[abs(index) % palette.count] }

    static func color(for text: String) -> Color {
        var hash = 5381
        for u in text.lowercased().unicodeScalars { hash = (hash &* 33) &+ Int(u.value) }
        return color(hash)
    }
}

/// Il logo di Inbooox: una busta con la faccia. Le tre "o" del nome sono i due occhi e la bocca stupita.
struct LogoMark: View {
    var size: CGFloat = 9

    var body: some View {
        let w = size * 3.2
        let h = w * 0.74
        ZStack {
            RoundedRectangle(cornerRadius: w * 0.17, style: .continuous).fill(Theme.accentFill)
            Path { p in
                p.move(to: CGPoint(x: w * 0.07, y: h * 0.12))
                p.addLine(to: CGPoint(x: w * 0.5, y: h * 0.56))
                p.addLine(to: CGPoint(x: w * 0.93, y: h * 0.12))
            }
            .stroke(Color.white.opacity(0.35), style: StrokeStyle(lineWidth: max(1, w * 0.05), lineCap: .round, lineJoin: .round))
            ForEach([0.32, 0.68], id: \.self) { x in
                Circle().fill(Color.white).frame(width: w * 0.24, height: w * 0.24)
                    .overlay(Circle().fill(Color.black.opacity(0.8)).frame(width: w * 0.1, height: w * 0.1).offset(x: w * 0.03, y: w * 0.02))
                    .position(x: w * x, y: h * 0.4)
            }
            Circle().strokeBorder(Color.white, lineWidth: max(1, w * 0.045)).frame(width: w * 0.15, height: w * 0.15)
                .position(x: w * 0.5, y: h * 0.78)
        }
        .frame(width: w, height: h)
        .accessibilityLabel("Inbooox")
    }
}

// Liquid Glass di sistema (macOS 26). Sulle versioni precedenti si ripiega sui materiali classici.
extension View {
    /// Pulsante principale: vetro colorato nel colore dell'app.
    @ViewBuilder func prominent() -> some View {
        if #available(macOS 26.0, *) { buttonStyle(.glassProminent).tint(Theme.accentFill) }
        else { buttonStyle(.borderedProminent).tint(Theme.accentFill) }
    }

    /// Pannello flottante dello strato di navigazione (barra dei moduli, avvisi).
    @ViewBuilder func glassPanel(cornerRadius: CGFloat) -> some View {
        let shape = RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
        if #available(macOS 26.0, *) { glassEffect(.regular, in: shape) }
        else { background(.regularMaterial, in: shape).overlay(shape.strokeBorder(.separator)) }
    }

    /// Evidenzia l'elemento selezionato con vetro colorato e reattivo al puntatore.
    @ViewBuilder func glassSelection(_ selected: Bool) -> some View {
        let shape = RoundedRectangle(cornerRadius: 11, style: .continuous)
        if #available(macOS 26.0, *) {
            glassEffect(selected ? .regular.tint(Theme.accent.opacity(0.28)).interactive() : .identity, in: shape)
        } else {
            background(selected ? Theme.accent.opacity(0.14) : Color.clear, in: shape)
        }
    }
}

struct Avatar: View {
    let name: String
    let seed: String
    var size: CGFloat = 34

    private var initials: String {
        let words = name.split(whereSeparator: { !$0.isLetter && !$0.isNumber }).prefix(2)
        let letters = words.compactMap { $0.first }.map(String.init).joined().uppercased()
        return letters.isEmpty ? "?" : letters
    }

    var body: some View {
        let color = Theme.color(for: seed)
        Circle().fill(color.opacity(0.16))
            .overlay(Text(initials).font(.system(size: size * 0.38, weight: .semibold, design: .rounded)).foregroundStyle(color))
            .frame(width: size, height: size)
    }
}

enum Format {
    private static func make(_ format: String) -> DateFormatter {
        let f = DateFormatter()
        f.locale = Locale(identifier: "it_IT")
        f.dateFormat = format
        return f
    }
    private static let time = make("HH:mm")
    private static let weekday = make("EEE")
    private static let dayMonth = make("d MMM")
    private static let short = make("dd/MM/yy")
    private static let long = make("EEEE d MMMM yyyy, HH:mm")
    private static let dayTitle = make("EEEE d MMMM")
    private static let monthTitle = make("MMMM yyyy")
    private static let stamp = make("d MMMM yyyy, HH:mm")
    private static let moment = make("EEE d MMM, HH:mm")
    private static let monthName = make("MMMM")

    static func list(_ date: Date) -> String {
        let cal = Calendar.current
        if cal.isDateInToday(date) { return time.string(from: date) }
        if cal.isDateInYesterday(date) { return "Ieri" }
        if let days = cal.dateComponents([.day], from: date, to: Date()).day, days >= 0, days < 6 { return weekday.string(from: date) }
        if cal.component(.year, from: date) == cal.component(.year, from: Date()) { return dayMonth.string(from: date) }
        return short.string(from: date)
    }
    static func long(_ date: Date) -> String { long.string(from: date) }
    static func time(_ date: Date) -> String { time.string(from: date) }
    static func dayTitle(_ date: Date) -> String { dayTitle.string(from: date).capitalized(with: Locale(identifier: "it_IT")) }
    static func monthTitle(_ date: Date) -> String { monthTitle.string(from: date).capitalized(with: Locale(identifier: "it_IT")) }
    static func stamp(_ date: Date) -> String { stamp.string(from: date) }
    /// Giorno e ora di un punto della timeline: "mar 18 nov, 09:10".
    static func moment(_ date: Date) -> String { moment.string(from: date) }
    static func monthName(_ date: Date) -> String { monthName.string(from: date).capitalized(with: Locale(identifier: "it_IT")) }
}

extension FolderRole {
    var icon: String {
        switch self {
        case .inbox: return "tray"
        case .starred: return "star"
        case .sent: return "paperplane"
        case .drafts: return "doc"
        case .archive: return "archivebox"
        case .spam: return "exclamationmark.octagon"
        case .trash: return "trash"
        case .other: return "folder"
        }
    }
}

struct BannerView: View {
    let banner: Banner
    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: banner.isError ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                .foregroundStyle(banner.isError ? Color.orange : Color.green)
            Text(banner.text).font(.callout).lineLimit(3)
        }
        .padding(.horizontal, 16).padding(.vertical, 10)
        .glassPanel(cornerRadius: 20)
        .frame(maxWidth: 520)
        .padding(.bottom, 18)
        .transition(.move(edge: .bottom).combined(with: .opacity))
    }
}

/// Intestazione comune delle colonne: titolo in tondo, sottotitolo, azioni a destra.
struct PaneHeader<Trailing: View>: View {
    let title: String
    var subtitle: String = ""
    @ViewBuilder var trailing: Trailing

    var body: some View {
        HStack(alignment: .center, spacing: 10) {
            VStack(alignment: .leading, spacing: 1) {
                Text(title).font(.title3.weight(.semibold)).lineLimit(1)
                if !subtitle.isEmpty { Text(subtitle).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
            }
            Spacer(minLength: 8)
            trailing
        }
        .padding(.horizontal, 16).padding(.vertical, 10)
    }
}

/// Selettore delle sezioni dell'app, in cima a ogni barra laterale (come i navigatori di Xcode).
struct ModuleSwitcher: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        Picker("Sezione", selection: $model.module) {
            ForEach(Module.allCases) { module in
                Label(module.title, systemImage: module.icon).labelStyle(.iconOnly).help(module.title).tag(module)
            }
        }
        .pickerStyle(.segmented).labelsHidden()
        .padding(.horizontal, 10).padding(.top, 4).padding(.bottom, 8)
    }
}

/// Categorie della posta in arrivo, a pillole come in Mail.
struct CategoryPills: View {
    @Binding var selection: FocusFilter

    private func icon(_ f: FocusFilter) -> String {
        switch f {
        case .all: return "tray.full"
        case .primary: return "person"
        case .other: return "megaphone"
        }
    }

    var body: some View {
        HStack(spacing: 6) {
            ForEach(FocusFilter.allCases) { f in
                let selected = selection == f
                Button { selection = f } label: {
                    HStack(spacing: 5) {
                        Image(systemName: icon(f)).font(.footnote.weight(.semibold))
                        if selected { Text(f.rawValue).font(.subheadline.weight(.semibold)) }
                    }
                    .padding(.horizontal, selected ? 12 : 10).frame(height: 26)
                    .frame(maxWidth: selected ? .infinity : nil)
                    .foregroundStyle(selected ? Color.white : Color.secondary)
                    .background(selected ? AnyShapeStyle(Theme.accentFill) : AnyShapeStyle(.quaternary), in: Capsule())
                    .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .help(f == .all ? "Tutti i messaggi" : (f == .primary ? "Principale: messaggi di persone" : "Altro: newsletter e notifiche automatiche"))
                .accessibilityLabel(f.rawValue)
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
        .animation(.snappy(duration: 0.2), value: selection)
    }
}
