#!/usr/bin/env python3
"""Build an unsigned OpenDCS2026 OPC/TSEP from the existing app build.
Python 3 standard library only. Does not run Tekla's Windows TSEP Builder.
Run: python packaging/build_tsep.py [output_directory]
"""
import hashlib
import io
import json
import struct
import sys
import uuid
import zipfile
import zlib
from pathlib import Path
from xml.etree import ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
OUT = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else ROOT.parent / 'deliverables'
VERSION = '0.9.0'
NS = uuid.UUID('a3bd1f0c-1a72-4ebc-8d42-a57654cc1039')
REL_NS = 'http://schemas.openxmlformats.org/package/2006/relationships'
CT_NS = 'http://schemas.openxmlformats.org/package/2006/content-types'
REL_TYPE = 'http://schemas.microsoft.com/opc/2006/06/sample/document'
NAME = 'Daywalker_Color_Studio_2026_0.9.0.tsep'


def png_icon():
    # Daywalker brand icon.
    return (ROOT / 'src/Assets/DaywalkerIcon.png').read_bytes()


def xml(element):
    ET.indent(element, space='  ')
    return ET.tostring(element, encoding='utf-8', xml_declaration=True)


def uri(source):
    return 'SOURCEDIR%5C' + source.replace('\\', '%5C').replace(' ', '%20')


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    icon = png_icon()
    (ROOT / 'packaging/Macro/OpenDCS2026.png').write_bytes(icon)
    (ROOT / 'packaging/Macro/Daywalker Color Studio.png').write_bytes(icon)
    payload = {}
    # Keep the original project layout so START and capture scripts work after installation.
    for folder in ['app', 'docs', 'tools', 'third-party']:
        for path in sorted((ROOT / folder).rglob('*')):
            if path.is_file():
                payload[path.relative_to(ROOT).as_posix()] = path.read_bytes()
    for name in ['START.cmd', 'CAPTURE_DRAWING_STATE.cmd', 'README_AR.md', 'LICENSE.txt']:
        payload[name] = (ROOT / name).read_bytes()
    assert payload['app/Daywalker.ColorStudio.exe'].startswith(b'MZ')
    assert not any(Path(n).name.lower().startswith(('tekla.', 'dcs_verify')) for n in payload)
    source_name = 'OpenDCS2026_Source.zip'
    payload[source_name] = b''  # Filled after generating definition below.
    tep = ET.Element('TEP', Version='2.0')
    product = ET.SubElement(tep, 'Product', Id='OpenDCS2026',
        UpgradeCode=str(uuid.uuid5(NS, 'product')).upper(), Version=VERSION,
        Language='1033', Name='Daywalker Color Studio',
        Manufacturer='Daywalker', Description='Independent drawing color tool for Tekla 2026. Development build; native validation pending.',
        IconPath='%TEPDEFINITIONFILEFOLDER%\\Macro\\OpenDCS2026.png', Type='Extension')
    versions = ET.SubElement(product, 'TeklaVersions')
    for tag in ['TeklaVersion', 'MinTeklaVersion', 'MaxTeklaVersion']:
        ET.SubElement(versions, tag, Name='2026.0')
    sources = ET.SubElement(tep, 'SourcePathVariables')
    for key in ['Payload', 'Macro']:
        ET.SubElement(sources, 'SourcePathVariable', Id=key, Value='%TEPDEFINITIONFILEFOLDER%\\' + key)
    targets = ET.SubElement(tep, 'TargetPathVariables')
    ET.SubElement(targets, 'PathVariable', Id='ExtensionRoot', Value='%commonEnvFolder%\\extensions\\OpenDCS2026')
    target_ids = {'': 'ExtensionRoot'}
    for i, parent in enumerate(sorted({'' if str(Path(n).parent) == '.' else str(Path(n).parent) for n in payload})):
        if not parent:
            continue
        key = 'TargetDir' + str(i)
        target_ids[parent] = key
        ET.SubElement(targets, 'PathVariable', Id=key, Value='%ExtensionRoot%\\' + parent.replace('/', '\\'))
    for key, suffix in [('ModelMacros', 'modeling'), ('DrawingMacros', 'drawings')]:
        ET.SubElement(targets, 'PathVariable', Id=key, Value='%commonEnvFolder%\\macros\\' + suffix)
    component = ET.SubElement(tep, 'Component', Id='OpenDCSFiles', Guid=str(uuid.uuid5(NS, 'component')).upper())
    entries = {}
    for i, name in enumerate(sorted(payload)):
        parent = str(Path(name).parent)
        if parent == '.': parent = ''
        source = 'Payload\\' + name.replace('/', '\\')
        ET.SubElement(component, 'File', Id='payload_' + str(i), Source='%Payload%\\' + name.replace('/', '\\'), Target='%' + target_ids[parent] + '%')
        entries[uri(source)] = payload[name]
    for launcher in ['OpenDCS2026', 'Daywalker Color Studio']:
        for suffix in ['cs', 'png']:
            name = launcher + '.' + suffix
            entries[uri('Macro\\' + name)] = (ROOT / 'packaging/Macro' / name).read_bytes()
            for target in ['ModelMacros', 'DrawingMacros']:
                file_id = target + '_' + suffix if launcher == 'OpenDCS2026' else target + '_Daywalker_' + suffix
                ET.SubElement(component, 'File', Id=file_id, Source='%Macro%\\' + name, Target='%' + target + '%')
    feature = ET.SubElement(tep, 'Feature', Id='OpenDCSFeature', Title='Daywalker Color Studio')
    ET.SubElement(feature, 'ComponentRef', ReferenceId='OpenDCSFiles')
    manifest = xml(tep)
    (ROOT / 'packaging/Manifest.xml').write_bytes(manifest)
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, 'w', zipfile.ZIP_DEFLATED) as src:
        for path in sorted(ROOT.rglob('*')):
            rel = path.relative_to(ROOT)
            if not path.is_file() or any(p in ('bin', 'obj', 'app', '__pycache__', 'Payload', 'dist', '.git') for p in rel.parts): continue
            if path.name in ('SHA256SUMS.txt', 'tsep_validation.json') or path.suffix in ('.tsep', '.zip'): continue
            src.writestr('ColorStudio/' + rel.as_posix(), path.read_bytes())
    entries[uri('Payload\\' + source_name)] = buffer.getvalue()
    rels = ET.Element('Relationships', xmlns=REL_NS)
    for i, part in enumerate(sorted(entries)):
        ET.SubElement(rels, 'Relationship', Type=REL_TYPE, Target='/' + part, Id='R' + str(i))
    content_types = ET.Element('Types', xmlns=CT_NS)
    extensions = {Path(n.replace('%5C', '/')).suffix[1:] for n in entries} | {'xml', 'png', 'rels'}
    for ext in sorted(extensions):
        mime = {'xml': 'text/xml', 'rels': 'application/vnd.openxmlformats-package.relationships+xml'}.get(ext, 'application/octet-stream')
        ET.SubElement(content_types, 'Default', Extension=ext, ContentType=mime)
    entries.update({'Manifest.xml': manifest, 'Icon.png': icon, '_rels/.rels': xml(rels), '[Content_Types].xml': xml(content_types)})
    target = OUT / NAME
    with zipfile.ZipFile(target, 'w', zipfile.ZIP_DEFLATED) as archive:
        for name, data in entries.items(): archive.writestr(name, data)
    validate(target)


def validate(path):
    with zipfile.ZipFile(path) as z:
        assert z.testzip() is None
        names = set(z.namelist())
        assert len(names) == len(z.namelist())
        manifest = ET.fromstring(z.read('Manifest.xml'))
        product = manifest.find('Product')
        assert product.get('Id') == 'OpenDCS2026'
        assert product.get('Version') == VERSION
        assert product.get('Name') == 'Daywalker Color Studio'
        assert product.get('Type') == 'Extension'
        assert all(v.get('Name') == '2026.0' for v in product.find('TeklaVersions'))
        targets = {v.get('Id'): v.get('Value') for v in manifest.find('TargetPathVariables')}
        def expand(value):
            for _ in range(10):
                previous = value
                for k, v in targets.items(): value = value.replace('%' + k + '%', v)
                if value == previous: break
            return value
        installed = set()
        referenced = set()
        for item in manifest.findall('./Component/File'):
            source = item.get('Source').replace('%Payload%', 'Payload').replace('%Macro%', 'Macro')
            part = uri(source)
            assert part in names, part
            referenced.add(part)
            target = expand(item.get('Target'))
            assert target.startswith('%commonEnvFolder%\\'), target
            assert '%' not in target.replace('%commonEnvFolder%', '')
            assert '..' not in target
            location = target + '\\' + source.split('\\')[-1]
            assert location.lower() not in installed, location
            installed.add(location.lower())
        relationships = ET.fromstring(z.read('_rels/.rels'))
        assert {r.get('Target').lstrip('/') for r in relationships} == referenced
        assert {n for n in names if n.startswith('SOURCEDIR')} == referenced
        assert any('macros\\modeling\\opendcs2026.cs' in n for n in installed)
        assert any('macros\\drawings\\opendcs2026.cs' in n for n in installed)
        assert any('macros\\drawings\\daywalker color studio.cs' in n for n in installed)
        assert any('macros\\modeling\\daywalker color studio.cs' in n for n in installed)
        for name in names:
            assert 'dcs_verify' not in name.lower()
            assert not Path(name.replace('%5C', '/')).name.lower().startswith('tekla.')
        source = zipfile.ZipFile(io.BytesIO(z.read(uri('Payload\\OpenDCS2026_Source.zip'))))
        assert source.testzip() is None
        assert 'ColorStudio/packaging/build_tsep.py' in source.namelist()
        result = {'package': path.name, 'bytes': path.stat().st_size, 'sha256': hashlib.sha256(path.read_bytes()).hexdigest(),
            'archive_entries': len(names), 'install_file_records': len(installed), 'source_files': len(source.namelist()),
            'zip_crc': 'passed', 'manifest_payload_relationships': 'passed', 'unique_install_paths': 'passed',
            'modeling_and_drawing_launchers': 'present', 'native_tsep_installation': 'NOT TESTED',
            'native_macro_compilation_and_launch': 'NOT TESTED', 'native_tekla_effect': 'NOT TESTED', 'signed': False}
    (OUT / (path.stem + '_validation.json')).write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps(result, indent=2))

if __name__ == '__main__': main()
