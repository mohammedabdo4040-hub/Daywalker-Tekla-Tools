# Daywalker GA Studio — Tekla Structures 2026

<img src="../../docs/images/icon-ga-studio.png" width="64" align="right">

A toolbox for **GA and erection drawings**: it reads the drawing, cleans it up, places assembly marks, adds dimensions and tables, and can run all of that on many drawings in one batch.

![GA Studio](../../docs/images/ga-studio.png)

**Download:** [Daywalker_GA_Studio_2026_1.3.0.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/ga-studio-v1.3.0)

## Features

- **Read drawing** by assembly (main part, profile and name) or by all parts, with counts per view: visible, behind, cut, outside, hidden, marked.
- **Clean-up:** hide parts hidden behind others, cut parts and parts outside the view; turn off grid-axis lines; apply line colour and type per member type.
- **Assembly marks:** text, size, frame, direction and position along the member; staggering of neighbouring marks and overlap avoidance; restyle existing marks.
- **Rules** per member type, **Arrange** selected marks, **TOS levels**, and a pre-issue **Check**.
- **Tables (1.1):** mark table (optionally with names), phase table (count and weight per phase), anchor-bolt table, and drawing weight saved to the drawing as `DW_GA_WEIGHT` and `DW_GA_ASSEMBLIES` for the title block (`DRAWING.USERDEFINED.DW_GA_WEIGHT`).
- **Dimensions (1.2–1.3):** column positions, levels (base, top, highest point), grid-line dimensions with overall line, offsets of columns from the nearest grid, and "Space all dimension lines" to tidy crowded views.
- **Batch:** apply clean-up, marks, tables and dimensions to all ticked GA drawings in the background. **Undo GA changes** removes what the tool added.
- Settings and exclusions are saved with the model and shared with Color Studio.

## Usage

1. Install the `.tsep` (see the [main README](../../README.md#install-any-tool)) and restart Tekla.
2. Open a GA drawing, then start **Daywalker GA Studio** from *Applications & components* / *Macros*.
3. *Read open drawing* → work through the tabs (Clean-up, Marks, Levels, Tables, Dims, Check) → save the drawing in Tekla when you are happy.
4. For many drawings: tick them in the **Batch** tab and run.

## Notes

- Distributed as a free binary. The source code is not published yet.
- Third-party components: see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

---

<div dir="rtl">

## بالعربية

أداة للوحات GA والتركيب: قراءة اللوحة بالأسيمبلي، والتنظيف (إخفاء المخفي والمقطوع وخارج الفيو)، وماركات الأسيمبلي مع منع التداخل، وقواعد لكل نوع عضو، ومناسيب TOS، وجداول الماركات والمراحل والأشاير، ووزن اللوحة في جدول العنوان، وأبعاد الأعمدة والمناسيب والجريد، ومعالجة دفعة لوحات (Batch) مع إمكانية التراجع عن تعديلات الأداة.

التشغيل: افتح لوحة GA ثم شغّل **Daywalker GA Studio** من Applications & components.

</div>
