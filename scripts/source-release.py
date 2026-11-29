"""Package the source, reviewed evidence, and portable example wallpapers."""
import hashlib
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

root = Path(__file__).resolve().parents[1]
release = root / "artifacts"
release.mkdir(exist_ok=True)

def archive(output, entries, base):
    with ZipFile(output, "w", ZIP_DEFLATED) as target:
        for path in sorted(entries):
            if path.is_file():
                target.write(path, path.relative_to(base))
    with ZipFile(output) as result:
        if result.testzip() is not None:
            raise ValueError(f"Archive verification failed for {output.name}")

sample_dir = release / "wallpapers"
sample_dir.mkdir(exist_ok=True)
for folder in sorted((root / "Samples").iterdir()):
    if folder.is_dir():
        archive(sample_dir / (folder.name + ".wallpack"), folder.rglob("*"), folder)

source = [root / name for name in ("README.md", ".gitignore", "Directory.Build.props")]
for directory in ("src", "scripts", "installer", "Samples", "Templates", "notices"):
    for path in (root / directory).rglob("*"):
        if not {"obj", "bin", "__pycache__"}.intersection(path.relative_to(root).parts):
            source.append(path)
source.extend((root / "evidence").glob("*.json"))
source.extend((root / "evidence").glob("*.md"))
source.extend((root / "evidence").glob("*.txt"))
for section in ("integration", "performance", "urls"):
    source.extend(p for p in (root / "evidence" / section).iterdir()
                  if p.name != "web-preview.mp4")
source.extend((root / "evidence" / "dashboard").glob("*.json"))
source.extend((root / "evidence" / "dashboard-display").glob("*.json"))
archive(release / "Stillwall-source.zip", source, root)

deliverables = [release / "Stillwall-x64.msi", release / "Stillwall-source.zip",
                *sorted(sample_dir.glob("*.wallpack"))]
with (release / "SHA256SUMS.txt").open("w", encoding="utf-8") as output:
    for file in deliverables:
        with file.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        output.write(f"{digest}  {file.relative_to(release).as_posix()}\n")
