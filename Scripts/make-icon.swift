// Disegna l'icona di Inbooox (una busta con la faccia: le tre "o" sono occhi e bocca)
// e scrive le dimensioni richieste in Scripts/AppIcon.iconset.
// Uso: swift Scripts/make-icon.swift && iconutil -c icns Scripts/AppIcon.iconset -o Scripts/AppIcon.icns
import AppKit

func color(_ hex: Int, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: CGFloat((hex >> 16) & 0xFF) / 255, green: CGFloat((hex >> 8) & 0xFF) / 255, blue: CGFloat(hex & 0xFF) / 255, alpha: alpha)
}

func draw(size: Int) -> Data {
    let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let ctx = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: 0, space: space,
                        bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    let s = CGFloat(size) / 1024
    // Coordinate con origine in alto a sinistra, su una griglia 1024×1024.
    ctx.translateBy(x: 0, y: CGFloat(size))
    ctx.scaleBy(x: s, y: -s)

    // Sfondo: quadrato arrotondato verde ottanio.
    let tile = CGRect(x: 100, y: 100, width: 824, height: 824)
    let tilePath = CGPath(roundedRect: tile, cornerWidth: 186, cornerHeight: 186, transform: nil)
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -12 * s), blur: 28 * s, color: color(0x000000, 0.28))
    ctx.addPath(tilePath)
    ctx.setFillColor(color(0x0E7377))
    ctx.fillPath()
    ctx.restoreGState()
    ctx.saveGState()
    ctx.addPath(tilePath)
    ctx.clip()
    let gradient = CGGradient(colorsSpace: space, colors: [color(0x1C9A9B), color(0x0A5A60)] as CFArray, locations: [0, 1])!
    ctx.drawLinearGradient(gradient, start: CGPoint(x: 512, y: 100), end: CGPoint(x: 512, y: 924), options: [])
    ctx.restoreGState()

    // Busta bianca, leggermente inclinata.
    ctx.saveGState()
    ctx.translateBy(x: 512, y: 524)
    ctx.rotate(by: -7 * .pi / 180)
    let w: CGFloat = 600, h: CGFloat = 430
    let body = CGRect(x: -w / 2, y: -h / 2, width: w, height: h)
    let bodyPath = CGPath(roundedRect: body, cornerWidth: 74, cornerHeight: 74, transform: nil)
    ctx.setShadow(offset: CGSize(width: 0, height: -14 * s), blur: 30 * s, color: color(0x003A3F, 0.45))
    ctx.addPath(bodyPath)
    ctx.setFillColor(color(0xFFFFFF))
    ctx.fillPath()
    ctx.setShadow(offset: .zero, blur: 0, color: nil)

    // Lembo della busta.
    ctx.saveGState()
    ctx.addPath(bodyPath)
    ctx.clip()
    ctx.move(to: CGPoint(x: -w / 2 + 28, y: -h / 2 + 34))
    ctx.addLine(to: CGPoint(x: 0, y: 34))
    ctx.addLine(to: CGPoint(x: w / 2 - 28, y: -h / 2 + 34))
    ctx.setStrokeColor(color(0x0E7377, 0.22))
    ctx.setLineWidth(26)
    ctx.setLineCap(.round)
    ctx.setLineJoin(.round)
    ctx.strokePath()
    ctx.restoreGState()

    // Occhi: due "o" spalancate che guardano di lato.
    for x in [-118.0, 118.0] {
        let eye = CGRect(x: x - 76, y: -58 - 76, width: 152, height: 152)
        ctx.setFillColor(color(0xFFFFFF))
        ctx.fillEllipse(in: eye)
        ctx.setStrokeColor(color(0x0E7377))
        ctx.setLineWidth(22)
        ctx.strokeEllipse(in: eye.insetBy(dx: 11, dy: 11))
        ctx.setFillColor(color(0x0B3B40))
        ctx.fillEllipse(in: CGRect(x: x + 14 - 30, y: -50 - 30, width: 60, height: 60))
        ctx.setFillColor(color(0xFFFFFF))
        ctx.fillEllipse(in: CGRect(x: x + 26, y: -72, width: 18, height: 18))
    }
    // Bocca: la terza "o", stupita.
    ctx.setStrokeColor(color(0x0E7377))
    ctx.setLineWidth(24)
    ctx.strokeEllipse(in: CGRect(x: -44, y: 80, width: 88, height: 88))
    ctx.restoreGState()

    let image = ctx.makeImage()!
    return NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])!
}

let out = URL(fileURLWithPath: CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "Scripts/AppIcon.iconset")
try? FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
for (points, scale) in [(16, 1), (16, 2), (32, 1), (32, 2), (128, 1), (128, 2), (256, 1), (256, 2), (512, 1), (512, 2)] {
    let name = "icon_\(points)x\(points)\(scale == 2 ? "@2x" : "").png"
    try draw(size: points * scale).write(to: out.appendingPathComponent(name))
}
print("Icone scritte in \(out.path)")
