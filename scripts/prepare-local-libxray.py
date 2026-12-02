"""Apply the existing fetch-libxray.sh go/ class exclusion on Windows."""
import io
import os
import zipfile
from pathlib import Path

aar = Path(__file__).resolve().parents[1] / ".toolchain/libxray-v26.10.21/android/libxray-android/libXray.aar"
temporary = aar.with_suffix(".tmp")
with zipfile.ZipFile(aar) as source, zipfile.ZipFile(temporary, "w", zipfile.ZIP_DEFLATED) as target:
    for item in source.infolist():
        content = source.read(item)
        if item.filename == "classes.jar":
            buffer = io.BytesIO()
            with zipfile.ZipFile(io.BytesIO(content)) as classes, zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as output:
                for entry in classes.infolist():
                    if not entry.filename.startswith("go/"):
                        output.writestr(entry, classes.read(entry))
            content = buffer.getvalue()
        target.writestr(item, content)
os.replace(temporary, aar)
