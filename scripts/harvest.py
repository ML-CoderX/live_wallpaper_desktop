"""Generate per-user MSI components with HKCU repair keys and empty-folder cleanup."""
from pathlib import Path
import hashlib
import uuid
from xml.etree import ElementTree as ET

root=Path(__file__).resolve().parents[1]
payload=root/".build"/"app"
ns="http://wixtoolset.org/schemas/v4/wxs"
ET.register_namespace("", ns)
def add(node,tag,**attrs):
    return ET.SubElement(node,"{"+ns+"}"+tag,attrs)
def ident(prefix,path):
    return prefix+hashlib.sha256(path.casefold().encode()).hexdigest()[:24]
document=ET.Element("{"+ns+"}Wix")
dirs=add(add(document,"Fragment"),"DirectoryRef",Id="INSTALLFOLDER")
groups={name:add(add(document,"Fragment"),"ComponentGroup",Id=name+"Payload") for name in ("Desktop","Chromium")}
namespace=uuid.UUID("2850ae22-2cba-4b95-b764-78e108edfec7")
def visit(folder,node,directory):
    rel=folder.relative_to(payload).as_posix()
    group="Chromium" if rel=="players/cef" or rel.startswith("players/cef/") else "Desktop"
    component=add(groups[group],"Component",Id=ident("C",rel),Guid=str(uuid.uuid5(namespace,rel.casefold())),Directory=directory)
    add(component,"RegistryValue",Root="HKCU",Key=r"Software\Stillwall\Components",Name=ident("K",rel),Value="1",Type="integer",KeyPath="yes")
    add(component,"RemoveFolder",Id=ident("R",rel),On="uninstall")
    for entry in sorted(folder.iterdir(),key=lambda p:p.name.casefold()):
        path=entry.relative_to(payload).as_posix()
        if entry.is_dir():
            # Ship WinUI satellite resources for the languages exposed in Studio.
            if folder==payload and (entry/"Microsoft.ui.xaml.dll.mui").is_file() and entry.name.casefold() not in {"en-us","hi-in"}:
                continue
            dirname=ident("D",path)
            visit(entry,add(node,"Directory",Id=dirname,Name=entry.name),dirname)
        elif entry.suffix.lower()!=".pdb":
            add(component,"File",Id=ident("F",path),Name=entry.name,Source=str(entry))
visit(payload,dirs,"INSTALLFOLDER")
ET.indent(document)
ET.ElementTree(document).write(root/".build"/"Payload.wxs",encoding="utf-8",xml_declaration=True)

