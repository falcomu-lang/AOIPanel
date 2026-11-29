"""Render the --scratch-overlay fixture from its archived TIFF and actual DLL replies."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from math import hypot
from pathlib import Path
from shutil import copyfile

from PIL import Image, ImageDraw, ImageFont


BLUE, ORANGE = "#22BFFF", "#FF8442"
INK, MUTED, BORDER = "#152E40", "#415B6E", "#CBDAE0"


def edge(a, b):
    return tuple(sorted((a, b)))


def measured_edges(vertices):
    """Expand a pixel-edge polygon into unit edges, independently of its winding."""
    edges = Counter()
    for (x, y), (xx, yy) in zip(vertices, vertices[1:] + vertices[:1]):
        dx, dy = xx - x, yy - y
        assert not (dx and dy), "Fixture contour left the pixel lattice"
        sx, sy = (dx > 0) - (dx < 0), (dy > 0) - (dy < 0)
        for _ in range(abs(dx) + abs(dy)):
            nxt = (x + sx, y + sy)
            edges[edge((x, y), nxt)] += 1
            x, y = nxt
    return edges


def pixel_boundary(pixels):
    edges = Counter()
    for x, y in pixels:
        for neighbor, a, b in (
            ((x-1,y), (x,y), (x,y+1)), ((x+1,y), (x+1,y), (x+1,y+1)),
            ((x,y-1), (x,y), (x+1,y)), ((x,y+1), (x,y+1), (x+1,y+1)),
        ):
            if neighbor not in pixels:
                edges[edge(a, b)] += 1
    return edges


def dashed(draw, vertices, color, width, period):
    distance = 0
    for (x, y), (xx, yy) in zip(vertices, vertices[1:]):
        length = hypot(xx-x, yy-y)
        start = 0
        while start < length:
            phase = distance % period
            on = phase < period / 2
            n = min(length-start, (period / 2 if on else period)-phase)
            if on:
                def at(t):
                    return (x+(xx-x)*t/length, y+(yy-y)*t/length)
                draw.line((at(start), at(start+n)), fill=color, width=width)
            start += n
            distance += n


def crop_layers(image, box, scale, layers):
    width, height = box[2]-box[0], box[3]-box[1]
    crop = image.crop(box).resize((width*scale, height*scale), Image.Resampling.NEAREST).convert("RGB")
    draw = ImageDraw.Draw(crop)
    for is_review, path in layers:
        points = [((x-box[0])*scale, (y-box[1])*scale) for x, y in path + path[:1]]
        if is_review:
            dashed(draw, points, ORANGE, max(2, scale//4), 2*scale)
        else:
            draw.line(points, fill=BLUE, width=max(3, scale//3), joint="curve")
    return crop


def main(tray_dir, out):
    out.mkdir(parents=True, exist_ok=True)
    tray = json.loads((tray_dir/"tray.json").read_text(encoding="utf-8-sig"))
    assert tray["Detector"] == "TEST/scratch-pixel-outline/1"
    slot, = (s for s in tray["Slots"] if s["Defects"])
    defect, = slot["Defects"]
    camera, = (c for c in tray["Cameras"] if c["Id"] == slot["Camera"])
    file = tray_dir/camera["Image"]
    image = Image.open(file)
    assert image.mode == "L" and sha256(image.tobytes()).hexdigest().upper() == camera["PixelSha256"]
    # Ground truth comes from the TIFF alone, independently of the returned bounding box.
    pixels = {(i % image.width, i // image.width) for i, value in enumerate(image.tobytes()) if value == 211}
    boundary = pixel_boundary(pixels)
    layers, details = [], []
    for source in sorted(defect["Sources"], key=lambda s: s["IsSeamReview"]):
        submission, = (s for s in camera["ContourSubmissions"] if s["JobKey"] == source["JobKey"])
        path, = (p for p in submission["Paths"] if p["DefectIndex"] == 0 and p["ObjectIndex"] == 0)
        assert path["Closed"] and not submission["Error"]
        vertices = [(p["X"], p["Y"]+submission["SendStart"]) for p in path["Points"]]
        assert all(x == int(x) and y == int(y) for x,y in vertices)
        vertices = [(int(x), int(y)) for x,y in vertices]
        assert measured_edges(vertices) == boundary, "Returned contour does not follow TIFF scratch pixels"
        layers.append((source["IsSeamReview"], vertices))
        bounds = source["LocalBounds"]
        local = (bounds["X"]+bounds["W"]/2, bounds["Y"]+bounds["H"]/2)
        center = (local[0], local[1]+submission["SendStart"])
        pose = source["Pose"]
        assert pose["Valid"] and pose["AngleDeg"] == 0
        body = (local[0]-pose["OriginX"], local[1]-pose["OriginY"])
        assert body == (source["ProductU"], source["ProductV"]) == (40,20)
        details.append(dict(frame=source["Frame"], seam=source["IsSeamReview"], height=source["Height"],
                            sendStart=source["SendStart"], localCenter=local, tiffCenter=center, bodyCenter=body))
    assert [seam for seam, _ in layers] == [False, True] and details[0]["tiffCenter"] == details[1]["tiffCenter"]
    cx, cy = map(int, details[0]["tiffCenter"])
    box = (cx-28, cy-12, cx+28, cy+12)
    summary = dict(tray=tray["Id"], camera=camera["Id"], column=slot["Column"], row=slot["Row"],
                   scratchPixels=len(pixels), boundaryUnitEdges=len(boundary), mismatchedEdges=[0,0],
                   pixelSha256=camera["PixelSha256"], sources=details)
    (out/"results.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    copyfile(file, out/"CAM2-original.tif")
    copyfile(tray_dir/"tray.json", out/"tray.json")
    annotated = image.convert("RGB")
    annotated.paste(crop_layers(image, box, 16, layers).resize((56,24), Image.Resampling.LANCZOS), box[:2])
    annotated.save(out/"CAM2-overlay.tif", compression="tiff_lzw")

    page = Image.new("RGB", (1600,1120), "#F1F5F6")
    draw = ImageDraw.Draw(page)
    def text(x, y, label, size, color=INK, bold=False):
        font = ImageFont.truetype("msjhbd.ttc" if bold else "msjh.ttc", size)
        draw.text((x,y),label,font=font,fill=color,anchor="lt")
    def panel(bounds):
        draw.rounded_rectangle(bounds, radius=16, fill="white", outline=BORDER, width=2)
    def legend(x,y,color,label,dash=False):
        if dash:
            dashed(draw, [(x,y+10),(x+45,y+10)], color, 5, 14)
        else:
            draw.line((x,y+10,x+45,y+10),fill=color,width=5)
        text(x+55,y,label,20)

    text(46,30,"同一條刮傷的兩次送檢",48,bold=True)
    text(48,97,f"CAM {camera['Id']}　／　第 {slot['Column']} 列・第 {slot['Row']} 行　／　模擬刮傷，兩次輪廓均取自測試 DLL 的實際回傳",25,MUTED)
    panel((44,151,433,703));panel((451,151,1556,703))
    text(68,177,"刮傷在整盤的位置",27,bold=True)
    thumb_size=(192,450)
    thumb=image.resize(thumb_size,Image.Resampling.LANCZOS).convert("RGB")
    origin=(72,229)
    page.paste(thumb,origin)
    def location(x,y):
        return (origin[0]+x*thumb.width/image.width, origin[1]+y*thumb.height/image.height)
    for s in tray["Slots"]:
        b=s["Bounds"]
        draw.rectangle([location(b["X"],b["Y"]), location(b["Right"],b["End"])],
                       outline="#54BBB6" if s["Defects"] else "#7B8A93",width=1)
    pt=location(cx,cy)
    draw.ellipse((pt[0]-8,pt[1]-8,pt[0]+8,pt[1]+8),outline="#FFD873",width=3)
    draw.line((pt[0]+8,pt[1],282,pt[1]),fill="#CF9638",width=2)
    text(282,pt[1]-28,"刮傷中心",20,bold=True)
    text(282,pt[1]+12,f"({cx}, {cy})",20)
    text(282,642,f"{image.width} × {image.height}",19,MUTED)
    text(482,177,"同一處原圖放大 18 倍",29,bold=True)
    legend(960,183,BLUE,"原幅");legend(1103,183,ORANGE,"補判合圖",True)
    zoom=crop_layers(image,box,18,layers)
    page.paste(zoom,(499,235))
    text(499,673,"兩條線畫在同一座標，藍色實線在下，橘色虛線在上。",18,MUTED)

    raw, review = details
    for index, (title, selected) in enumerate([
        ("原 TIFF 像素",[]),
        (f"第 {raw['frame']} 幅含重疊　{raw['height']} 行",layers[:1]),
        (f"第 {review['frame']}＋{review['frame']+1} 幅補判　{review['height']} 行",layers[1:]),
    ]):
        x=44+index*510
        panel((x,723,x+492,997))
        text(x+20,741,title,24,bold=True)
        page.paste(crop_layers(image,box,8,selected),(x+22,783))
    u,v=raw["bodyCenter"]
    text(48,1015,f"刮傷框中心　TIFF ({cx}, {cy})　／　產品本體 ({u:g}, {v:g}) 參考 px",27,bold=True)
    text(48,1061,f"刮傷 {len(pixels)} 個像素・邊界 {len(boundary)} 條單位邊・兩次比對均相差 0 條・結算 1 筆缺陷",20,MUTED)
    text(48,1093,"盤號　"+tray["Id"],15,MUTED)
    page.save(out/"刮傷輪廓對照.png")
    print(json.dumps(summary, ensure_ascii=False))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("tray_dir", type=Path)
    parser.add_argument("out", type=Path)
    args = parser.parse_args()
    main(args.tray_dir,args.out)
