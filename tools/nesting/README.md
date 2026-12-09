# Daywalker Nesting Studio — Tekla Structures 2026 (beta)

<img src="../../docs/images/icon-nesting.png" width="64" align="right">

Nests **plates and profiles** taken straight from the Tekla model, or from native **NC1 / DSTV** files, and exports cutting layouts to **DXF** (and DWG through AutoCAD, if installed) together with quantities.

**Download:** [Daywalker_Nesting_2026_0.21.7.tsep](https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools/releases/tag/nesting-v0.21.7) (≈ 69 MB, because it bundles the nesting engines and Node.js)

## Features

- Reads plates from the numbered model through your **Tekla NC settings** (real AK / IK / BO geometry, holes included), or imports `.nc1` files.
- Choose plate thicknesses, stock sheet sizes, cutting gap, sheet margin, angle step and grain direction.
- Several open nesting engines: **OpenNest** (NFP and physics), **Sparrow**, **PackingSolver**, **SVGnest** and a **DeepNest** port. Search levels: Fast, Balanced and Enhanced.
- Stock and **remnant inventory** (import/export JSON, keep last-sheet remnant), utilisation per sheet and in total.
- Checks consistency between NC files and the model (duplicate marks, material and mark mismatches).
- **DXF export** with editable mark and quantity text; DWG through desktop AutoCAD; export to external nesting/cutting software (CypCut, ProNest) via DXF; quantity export.

## Usage

1. Install the `.tsep` (see the [main README](../../README.md#install-any-tool)) and restart Tekla.
2. **Number the model**, then start **Daywalker Nesting Studio** from *Applications & components*.
3. Choose *Plates only* or *Profiles only*, enter the exact name of your plate NC settings, then *Read model* (or *Import NC files*).
4. Choose thicknesses and stock sheets, set gap, margin and angle step.
5. **Run nesting**, review warnings, sheet layouts and stock used / remaining, then export DXF.

## Notes

- Beta. Check every layout before cutting: hole nesting and cut order must be reviewed in your CAM software.
- Distributed as a free binary. The source code is not published yet.
- Bundled engines are open source (MIT, Apache-2.0, MPL-2.0, Boost, zlib and others). Full texts: [`third-party/`](third-party). Upstream sources: [Sparrow](https://github.com/JeroenGar/sparrow), [jagua-rs](https://github.com/JeroenGar/jagua-rs) (MPL-2.0), [PackingSolver](https://github.com/fontanf/packingsolver), [OpenNest](https://github.com/petrasvestartas/OpenNest), [SVGnest](https://github.com/Jack000/SVGnest), [DeepNestSharp](https://github.com/9swampy/DeepNestSharp), [Node.js](https://github.com/nodejs/node).

---

<div dir="rtl">

## بالعربية

تعشيق الصاج والقطاعات من موديل Tekla مباشرة (عن طريق إعدادات NC بعد الترقيم) أو من ملفات NC1، بعدة محركات مفتوحة المصدر، مع مخزون الألواح والبواقي (Remnants)، ونسبة الاستغلال، وتصدير DXF بنص المارك والكمية، وDWG عبر AutoCAD.

الخطوات: رقّم الموديل ← Plates only ← اسم إعداد NC ← Read model ← اختر السماكات والألواح ← Run nesting ← Export DXF.
نسخة تجريبية: راجع كل لوح قبل القص.

</div>
