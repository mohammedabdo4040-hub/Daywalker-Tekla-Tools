<div align="center">

# Daywalker Tekla Tools

**Free tools for Tekla Structures 2026, built by a steel detailer for steel detailers.**

Drawing colouring · GA / erection drawings · Plate nesting · Quantity reports

[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
![Tekla Structures 2026](https://img.shields.io/badge/Tekla%20Structures-2026-0a5aa4)
![Status: Beta](https://img.shields.io/badge/status-beta-orange)

[English](#english) · [العربية](#arabic)

</div>

---

<a id="english"></a>

## The tools

| | Tool | What it does | Version | Download |
|---|---|---|---|---|
| <img src="docs/images/icon-color-studio.png" width="40"> | **[Color Studio](tools/color-studio/README.md)** | Colours drawings by profile, class, phase or any UDA, adds a legend automatically, previews changes and can undo them. Includes the source code. | 0.9.0 beta | [.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/color-studio-v0.9.0) |
| <img src="docs/images/icon-ga-studio.png" width="40"> | **[GA Studio](tools/ga-studio/README.md)** | GA / erection drawings: clean-up, assembly marks, rules per member type, dimensions, mark, phase and anchor-bolt tables, and batch processing of many drawings. | 1.3.0 | [.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/ga-studio-v1.3.0) |
| <img src="docs/images/icon-nesting.png" width="40"> | **[Nesting Studio](tools/nesting/README.md)** | Nests plates and profiles straight from the Tekla model or from NC1 files, using several open nesting engines. Exports DXF and quantities. | 0.21.7 beta | [.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/nesting-v0.21.7) |
| <img src="docs/images/icon-reports.png" width="40"> | **[Reports](tools/reports/README.md)** | Quantity reports for steel structures (assembly list, single-part list, fasteners and more), exported to formatted Excel and searchable PDF, including Arabic. | 0.13.10 | [.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/reports-v0.13.10) |

<p align="center">
  <img src="docs/images/color-studio.png" width="49%" alt="Color Studio">
  <img src="docs/images/ga-studio.png" width="49%" alt="GA Studio">
</p>

## Install (any tool)

1. Download the `.tsep` file from the tool's **[Release](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases)**.
2. Close Tekla Structures. Open **Tekla Structures Extension Manager** and import the `.tsep`, or double-click it.
3. Start Tekla Structures 2026, open a model, then start the tool from **Applications & components** (search for "Daywalker").

Requirements: Windows 10/11 x64, Tekla Structures **2026.0**, .NET Framework 4.8 (installed with Tekla).

## Status and disclaimer

- These are **community tools** made in my own time. They are not made, endorsed or supported by Trimble.
- Color Studio and Nesting Studio are marked **beta**. **Always try a tool on a copy of your model first** and check every drawing and report before you issue it.
- The software is provided "as is", without warranty of any kind (see [LICENSE](LICENSE)). You are responsible for checking every drawing, quantity and cutting file the tools produce.
- Tekla Structures is a trademark of Trimble Inc.

## Licence

- Source code and documentation in this repository: **[MIT](LICENSE)**.
- Release binaries (`.tsep`) of all four tools are **free to use for personal and commercial work** and may be shared unchanged. GA Studio, Nesting Studio and Reports are published as binaries for now; their source code may follow.
- Bundled third-party components keep their own licences. See each tool's `third-party` notices.

## Contributing

Bug reports, ideas, translations and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md). Issues marked **good first issue** are a good place to start.

---

<a id="arabic"></a>

<div dir="rtl">

## بالعربية

**أدوات مجانية لبرنامج Tekla Structures 2026، صنعها مهندس تفصيل حديد لزملائه في المهنة.**

| الأداة | ماذا تفعل |
|---|---|
| **Color Studio** | تلوين اللوحات حسب البروفايل أو الكلاس أو المرحلة أو أي UDA، مع ليجند تلقائي ومعاينة قبل التطبيق وتراجع. الكود المصدري متاح. |
| **GA Studio** | لوحات GA والتركيب: تنظيف، ماركات الأسيمبلي، قواعد لكل نوع عضو، أبعاد، جداول الماركات والمراحل والأشاير، ومعالجة دفعة لوحات. |
| **Nesting Studio** | تعشيق (Nesting) الصاج والقطاعات من الموديل مباشرة أو من ملفات NC1 بعدة محركات مفتوحة، مع تصدير DXF والكميات. |
| **Reports** | تقارير كميات الحديد (Assembly List وSingle Part List والمسامير وغيرها) بصيغة Excel منسقة وPDF قابل للبحث، بما في ذلك العربية. |

### التثبيت

1. حمّل ملف ‎`.tsep`‎ من صفحة **Releases**.
2. أغلق Tekla، ثم افتح **Extension Manager** واستورد الملف، أو انقر عليه نقراً مزدوجاً.
3. شغّل Tekla Structures 2026، وافتح موديلاً، ثم شغّل الأداة من **Applications & components** (ابحث عن Daywalker).

### تنبيه

أدوات مجتمعية مجانية، غير تابعة لشركة Trimble. Color Studio وNesting نسخ تجريبية (Beta). **جرّب دائماً على نسخة من الموديل**، وراجع كل لوحة وتقرير قبل الإصدار. البرنامج مقدَّم كما هو دون أي ضمان.

### المساهمة

نرحب بالإبلاغ عن الأخطاء والاقتراحات والترجمة وطلبات الدمج (Pull Requests). ابدأ بالمهام الموسومة **good first issue**.

</div>
