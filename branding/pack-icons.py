from pathlib import Path
import struct
from PIL import Image
root=Path(__file__).resolve().parent
sizes=(16,20,24,32,40,48,64,128,256)
out=root/"raster"
for path in sorted(out.glob("*-256.png")):
    name=path.stem[:-4]
    frames=[(s,(out/f"{name}-{s}.png").read_bytes()) for s in sizes]
    offset=6+16*len(frames)
    entries=[]
    for size,data in frames:
        entries.append(struct.pack("<BBBBHHII",size%256,size%256,0,0,1,32,len(data),offset))
        offset+=len(data)
    ico=out/f"{name}.ico"
    ico.write_bytes(struct.pack("<HHH",0,1,len(frames))+b"".join(entries)+b"".join(data for _,data in frames))
    with Image.open(ico) as im:
        assert im.ico.sizes()=={(s,s) for s in sizes},name
        for s in sizes:
            frame=im.ico.getimage((s,s)).convert("RGBA")
            assert frame.size==(s,s)
            if name!="overlay-off":
                assert frame.getbbox(),name
            else:
                assert frame.getbbox() is None,name
print("Verified ICO dimensions and alpha content for all icon families.")
