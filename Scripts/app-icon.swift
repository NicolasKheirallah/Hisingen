import AppKit

// Draws the app icon from the same roofline the menu bar and the glyphs use.
// Run through Scripts/render-app-icon.sh, which compiles this file with the glyph geometry.

let output = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
let plateTop: UInt32 = 0x26282D, plateBottom: UInt32 = 0x0B0C0E, amber: UInt32 = 0xF2A93B
let trackAlpha: CGFloat = 0.3

func color(_ hex: UInt32, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: CGFloat(hex >> 16 & 255) / 255, green: CGFloat(hex >> 8 & 255) / 255,
            blue: CGFloat(hex & 255) / 255, alpha: alpha)
}

/// One drawing of the icon on a 1024 canvas. The small sizes have their own, because at 16 pixels a
/// scaled-down bar lands between pixels and turns to fog: here each bar edge sits on a boundary.
struct Master {
    var inset: CGFloat, left: CGFloat, length: CGFloat, stroke: CGFloat
    var roofTop: CGFloat, barTop: CGFloat, barHeight: CGFloat, filled: CGFloat

    static func forPixels(_ pixels: Int) -> Master {
        switch pixels {
        case ...16: Master(inset: 64, left: 192, length: 640, stroke: 84, roofTop: 384, barTop: 640, barHeight: 64, filled: 448)
        case ...32: Master(inset: 96, left: 192, length: 640, stroke: 64, roofTop: 368, barTop: 608, barHeight: 64, filled: 448)
        case ...64: Master(inset: 96, left: 176, length: 672, stroke: 58, roofTop: 362, barTop: 608, barHeight: 64, filled: 464)
        default: Master(inset: 100, left: 180, length: 664, stroke: 52, roofTop: 362, barTop: 611, barHeight: 52, filled: 430)
        }
    }
    var roof: CGPath {
        // At 16 pixels the nose would touch the bar; the clip keeps one clear row between them.
        let gap: CGFloat = inset == 64 ? 64 : 0
        return Roofline(x: left, y: roofTop, length: length, stroke: stroke).roof()
            .intersection(CGPath(rect: CGRect(x: 0, y: 0, width: 1024, height: barTop - gap), transform: nil))
    }
    var track: CGRect { CGRect(x: left, y: barTop, width: length, height: barHeight) }
    var fill: CGRect { CGRect(x: left, y: barTop, width: filled, height: barHeight) }
    /// A superellipse, close to the outline macOS gives its own icons.
    var plate: CGPath {
        let half = 512 - inset, path = CGMutablePath()
        for step in 0..<720 {
            let t = CGFloat(step) * .pi / 360, c = cos(t), s = sin(t)
            let point = CGPoint(x: 512 + half * copysign(pow(abs(c), 0.4), c), y: 512 + half * copysign(pow(abs(s), 0.4), s))
            step == 0 ? path.move(to: point) : path.addLine(to: point)
        }
        path.closeSubpath()
        return path
    }
}

func render(_ pixels: Int) -> Data {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels, bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                               bytesPerRow: 0, bitsPerPixel: 0)!.retagging(with: .sRGB)!
    let context = NSGraphicsContext(bitmapImageRep: rep)!.cgContext, master = Master.forPixels(pixels)
    context.translateBy(x: 0, y: CGFloat(pixels))
    context.scaleBy(x: CGFloat(pixels) / 1024, y: -CGFloat(pixels) / 1024)
    context.saveGState()
    context.addPath(master.plate)
    context.clip()
    context.drawLinearGradient(CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB),
                                          colors: [color(plateTop), color(plateBottom)] as CFArray, locations: [0, 1])!,
                               start: CGPoint(x: 512, y: master.inset), end: CGPoint(x: 512, y: 1024 - master.inset), options: [])
    context.restoreGState()
    context.setFillColor(color(0xFFFFFF)); context.addPath(master.roof); context.fillPath()
    context.setFillColor(color(0xFFFFFF, trackAlpha)); context.fill(master.track)
    context.setFillColor(color(amber)); context.fill(master.fill)
    return rep.representation(using: .png, properties: [:])!
}

func svg(_ path: CGPath, fill: String, opacity: CGFloat = 1) -> String {
    var data = ""
    func p(_ q: CGPoint) -> String { String(format: "%.2f %.2f", q.x, q.y) }
    path.applyWithBlock { element in
        let e = element.pointee
        switch e.type {
        case .moveToPoint: data += "M\(p(e.points[0]))"
        case .addLineToPoint: data += "L\(p(e.points[0]))"
        case .addQuadCurveToPoint: data += "Q\(p(e.points[0])) \(p(e.points[1]))"
        case .addCurveToPoint: data += "C\(p(e.points[0])) \(p(e.points[1])) \(p(e.points[2]))"
        case .closeSubpath: data += "Z"
        @unknown default: break
        }
    }
    return """
    <svg xmlns="http://www.w3.org/2000/svg" width="1024" height="1024" viewBox="0 0 1024 1024"><path d="\(data)" fill="\(fill)" fill-opacity="\(opacity)"/></svg>

    """
}

func write(_ data: Data, _ path: String) throws {
    let url = output.appendingPathComponent(path)
    try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
    try data.write(to: url)
}

for points in [16, 32, 128, 256, 512] {
    try write(render(points), "Hisingen.iconset/icon_\(points)x\(points).png")
    try write(render(points * 2), "Hisingen.iconset/icon_\(points)x\(points)@2x.png")
}

// The layered icon fills its canvas and the system cuts the plate, so the art is scaled from the
// 824-unit plate to the full 1024.
let master = Master.forPixels(1024), k = 1024 / (1024 - 2 * master.inset)
func layered(_ path: CGPath) -> CGPath { path.moved(-master.inset * k, -master.inset * k, scale: k) }
let assets = "Hisingen.icon/Assets/"
try write(Data(svg(layered(master.roof), fill: "#FFFFFF").utf8), assets + "roof.svg")
try write(Data(svg(layered(CGPath(rect: master.track, transform: nil)), fill: "#FFFFFF", opacity: trackAlpha).utf8), assets + "track.svg")
try write(Data(svg(layered(CGPath(rect: master.fill, transform: nil)), fill: "#F2A93B").utf8), assets + "charge.svg")
func srgb(_ hex: UInt32) -> String {
    String(format: "srgb:%.5f,%.5f,%.5f,1.00000", Double(hex >> 16 & 255) / 255, Double(hex >> 8 & 255) / 255, Double(hex & 255) / 255)
}
try write(Data("""
{
  "fill" : {
    "linear-gradient" : [ "\(srgb(plateTop))", "\(srgb(plateBottom))" ]
  },
  "groups" : [
    {
      "layers" : [
        { "glass" : false, "image-name" : "roof.svg", "name" : "roof" },
        { "glass" : false, "image-name" : "charge.svg", "name" : "charge" },
        { "glass" : false, "image-name" : "track.svg", "name" : "track" }
      ],
      "shadow" : { "kind" : "none", "opacity" : 0 },
      "translucency" : { "enabled" : false, "value" : 0.5 }
    }
  ],
  "supported-platforms" : { "squares" : [ "macOS" ] }
}

""".utf8), "Hisingen.icon/icon.json")
