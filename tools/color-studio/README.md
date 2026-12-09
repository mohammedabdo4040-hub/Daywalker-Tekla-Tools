# Daywalker Color Studio — Tekla Structures 2026 (beta)

<img src="../../docs/images/icon-color-studio.png" width="64" align="right">

Colours parts in Tekla drawings by **profile, class, phase, assembly position or any UDA**, adds a legend automatically, and lets you preview and undo the changes. Useful for erection drawings, client presentations and checking which members belong to which group.

![Color Studio](../../docs/images/color-studio.png)

**Download:** [Daywalker_Color_Studio_2026_0.9.0.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/color-studio-v0.9.0)

## Features

- **Six grouping modes:** profile, class, phase, assembly position, numeric UDA and text UDA.
- Line colours for visible, hidden and section lines, and a **face fill** with 50–100 % strength (white tint or open ANSI31 hatch).
- Works on the open drawing, on drawings selected in **Document Manager** ("Capture selected"), or on all drawings, filtered by drawing type and view.
- **Preview** before applying, **Undo last operation**, and **Restore drawing colours** for the parts the tool changed.
- Legend you can place by clicking, move and update on its own.
- Project colour schemes saved with the model, print palette, exclusions, "select in drawing", batch review and result reports.

## Usage

1. Install the `.tsep` (see the [main README](../../README.md#install-any-tool)) and restart Tekla.
2. Open **Daywalker Color Studio** from *Applications & components* (the model or drawing macro list).
3. **Group parts** → choose *Color by* and *Scan*.
4. **Choose drawings** → in Document Manager select drawings, then *Capture selected*.
5. **Drawing output** → choose which line types and fills to colour.
6. **Set colors** → adjust colours per group, then *Preview drawing* and *Apply*.

Keep the `OpenDCS2026` folder inside the model folder: it stores the project colours, the original state of changed parts and the undo journal. (*OpenDCS* = Open Daywalker Color Studio; the name is kept for compatibility with earlier versions.)

## Known limitations

- Tekla's drawing API exposes RGB hatch colours but no alpha, so face strength below 100 % is a lighter colour or an open hatch, **not true transparency**.
- Beta: tested by the author on his own models. Work on a copy of the model and check drawings before issuing them.
- The About box in the 0.9.0 binary still shows older development notes; the source here has the updated text and the next build will show it.

## Build from source

Source is in [`source/`](source). Requirements: Windows, .NET SDK 8 (or newer) and internet access for NuGet (Tekla.Structures.Drawing 2026.0.3, Newtonsoft.Json).

```powershell
cd tools\color-studio\source
.\BUILD.ps1                          # builds to .\app
python packaging\build_tsep.py dist  # optional: create the .tsep
```

Tests for the core logic are in `source/tests`.

## Licence

MIT. See [`source/LICENSE.txt`](source/LICENSE.txt) and [`source/third-party/NOTICES.md`](source/third-party/NOTICES.md).

---

<div dir="rtl">

## بالعربية

تلوين القطع في لوحات Tekla حسب البروفايل أو الكلاس أو المرحلة أو موقع الأسيمبلي أو أي UDA، مع ليجند تلقائي ومعاينة قبل التطبيق وتراجع عن آخر عملية.

**طريقة العمل:** Group parts ← Choose drawings (حدد اللوحات في Document Manager ثم Capture selected) ← Drawing output ← Set colors ← Preview ← Apply.

لا تحذف مجلد `OpenDCS2026` داخل مجلد الموديل، ففيه ألوان المشروع وسجل التراجع. نسبة الـ Face أقل من 100% هي تفتيح للون أو تهشير مفتوح، وليست شفافية حقيقية. النسخة تجريبية: اعمل على نسخة من الموديل.

</div>
