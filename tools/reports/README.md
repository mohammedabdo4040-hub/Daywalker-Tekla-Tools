# DAYWALKER Reports — Tekla Structures 2026

<img src="../../docs/images/icon-reports.png" width="64" align="right">

Quantity reports for steel structures, read straight from the Tekla model and exported to **formatted Excel** and **searchable PDF**, with proper **Arabic** text support.

**Download:** [Daywalker_Reports_2026_0.13.10.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/reports-v0.13.10)

## Features

- Main reports: **Assembly List** and **Single Part List**; more specialised reports under *More reports*, including **Fasteners** (bolts, nuts, washers, anchor rods; source: model part or native bolt group).
- **Grouped identical** rows (quantity, unit and total weight) or **Detailed** rows. All original part IDs are kept, so selecting a grouped row in the report selects all its parts in Tekla.
- **Material scope:** steel only, concrete only, or all. Show or hide bolts, nuts, washers and anchor rods separately.
- **Data review:** search by mark, name, profile, material, phase and class; include, exclude or invert the visible results; select parts in Tekla.
- Each report has its own summary page in PDF and summary sheet in Excel; Excel totals add the subtotals explicitly.

## Usage

1. Install the `.tsep` (see the [main README](../../README.md#install-any-tool)) and restart Tekla 2026.
2. Open **DAYWALKER Reports** from *Applications & components*, choose a report, then *Read model*.
3. Adjust *Content & rows* (e.g. *Steel only*, fastener types), keep *Grouped identical* or choose *Detailed*, then *Apply & recreate report*.
4. Review the data, then export **PDF** or **Excel**.

**Classification:** material comes from `MATERIAL_TYPE`; for older data only known grades count as steel. Fasteners modelled as parts are classified by name and profile (NUT and WASHER names matter); bolt groups whose name or standard says ANCHOR are treated as anchor rods. Unclear custom names should be checked in *Data review*.

## Notes

- Distributed as a free binary. The source code is not published yet.
- Third-party components: iTextSharp.LGPLv2.Core (LGPL; its source is included in the package), BouncyCastle (MIT), SkiaSharp (MIT), DejaVu fonts. Full texts: [`third-party/`](third-party).

---

<div dir="rtl">

## بالعربية

تقارير كميات الحديد من موديل Tekla مباشرة: Assembly List وSingle Part List وتقرير المسامير والصواميل والورد والأشاير، مع تجميع القطع المتطابقة، واختيار الخامة (حديد / خرسانة / الكل)، ومراجعة البيانات والبحث، وتحديد القطع في Tekla، وتصدير Excel منسق وPDF قابل للبحث يدعم العربية.

الخطوات: افتح DAYWALKER Reports ← اختر التقرير ← Read model ← Content & rows ← Apply & recreate report ← صدّر PDF أو Excel.

</div>
