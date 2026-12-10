import AppKit
import CoreGraphics

let side = 1024
let cs = CGColorSpace(name: CGColorSpace.sRGB)!
let ctx = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8,
    bytesPerRow: side * 4, space: cs, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
func color(_ n: UInt32, _ a: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: CGFloat((n >> 16) & 255) / 255, green: CGFloat((n >> 8) & 255) / 255,
            blue: CGFloat(n & 255) / 255, alpha: a)
}
func shape(_ rect: CGRect, _ radius: CGFloat) -> CGPath {
    CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
}
func fill(_ path: CGPath, _ tint: CGColor) { ctx.setFillColor(tint); ctx.addPath(path); ctx.fillPath() }
func outline(_ path: CGPath, _ tint: CGColor, _ width: CGFloat) {
    ctx.setStrokeColor(tint); ctx.setLineWidth(width); ctx.addPath(path); ctx.strokePath()
}
func gradient(_ path: CGPath, _ top: UInt32, _ bottom: UInt32, _ rect: CGRect) {
    ctx.saveGState(); ctx.addPath(path); ctx.clip()
    let g = CGGradient(colorsSpace: cs, colors: [color(top),color(bottom)] as CFArray, locations: [0,1])!
    ctx.drawLinearGradient(g, start: CGPoint(x:rect.midX,y:rect.maxY), end: CGPoint(x:rect.midX,y:rect.minY), options: [])
    ctx.restoreGState()
}
let frame = CGRect(x: 96, y: 96, width: 832, height: 832)
let plate = shape(frame, 188)
ctx.saveGState(); ctx.setShadow(offset: .init(width:0,height:-19), blur:44, color:color(0x071F18,0.44))
fill(plate,color(0x133C32)); ctx.restoreGState()
gradient(plate,0x296858,0x092D27,frame)
outline(shape(frame.insetBy(dx:4,dy:4),184),color(0xDBF5D7,0.23),5)
let outerDoc = CGRect(x:304,y:242,width:407,height:516)
let back = shape(outerDoc.offsetBy(dx:27,dy:30),54)
fill(back,color(0xACE3AB,0.22))
let page = shape(outerDoc,54)
ctx.saveGState(); ctx.setShadow(offset: .init(width:0,height:-16),blur:24,color:color(0x04231B,0.55))
fill(page,color(0xFCFFF0)); ctx.restoreGState()
gradient(page,0xFFFFED,0xDCECB6,outerDoc)
fill(shape(.init(x:363,y:658,width:123,height:26),13),color(0x6E9778))
for (y,w) in [(558,279),(484,279),(410,167)] {
    fill(shape(.init(x:363,y:y,width:w,height:29),14.5),color(0x195243))
}
let badge = CGPath(ellipseIn:.init(x:538,y:228,width:222,height:222),transform:nil)
ctx.saveGState(); ctx.setShadow(offset:.init(width:0,height:-9),blur:18,color:color(0x071E17,0.42))
fill(badge,color(0x123F32)); ctx.restoreGState()
outline(badge,color(0xD5F197),8)
let tick = CGMutablePath()
tick.move(to:.init(x:600,y:340));tick.addLine(to:.init(x:639,y:301));tick.addLine(to:.init(x:702,y:375))
ctx.setLineCap(.round);ctx.setLineJoin(.round)
outline(tick,color(0xE2F8AC),19)
let png = NSBitmapImageRep(cgImage:ctx.makeImage()!).representation(using:.png,properties:[:])!
try png.write(to: URL(fileURLWithPath:CommandLine.arguments[1]))
