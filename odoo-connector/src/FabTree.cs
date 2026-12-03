// Whole product, the way the Odoo module `ucase_fab` sends it (port of `models/fab.py: fab_tree` through the Odoo
// JSON-2 API). The Connector takes the information exactly as the Odoo module does - which
// holes are threads or countersinks comes from the CAD data file of the product (`<code>.cad.json`) and from the drawing.
//
// Every ticked bill of materials is walked down to the last level. The result is what the module puts into a whole
// product job and what LaserCAM already reads:
//   nodes - one row per place in the tree: code, name, qty (per parent), total (per one top product), level, parent
//           (code), make, nest, files;
//   nest  - the BOMs that go to nesting (each once);
//   steps - the STEP of the made products that do NOT go to nesting (assemblies, bending stages) - their 3D model;
//   cads  - the CAD data file of every product that has one.
// A product goes to nesting when its CAD data file names the stage "cut"; without that file - when a DXF is attached.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LaserCAM.SolidWorks;

namespace LaserCAM.OdooConnector
{
    public class FabNode
    {
        public string Code = "", Name = "", Parent = "";
        public double Qty, Total;
        public int Level;
        public bool Make, Nest;
        public List<string> Files = new List<string>();
        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object> { { "code", Code }, { "name", Name }, { "qty", Qty }, { "total", Total }, { "level", Level }, { "parent", Parent }, { "make", Make }, { "nest", Nest }, { "files", Files.ToArray() } };
        }
    }

    public class FabFile
    {
        public string Code = "", Name = "", B64 = "";
        public Dictionary<string, object> ToJson() { return new Dictionary<string, object> { { "code", Code }, { "name", Name }, { "b64", B64 } }; }
    }

    public class FabResult
    {
        public List<FabNode> Nodes = new List<FabNode>();
        public List<int> NestBomIds = new List<int>();
        public List<FabFile> Steps = new List<FabFile>();
        public List<FabFile> Cads = new List<FabFile>();
        public List<string> SkippedSteps = new List<string>();   // 3D models left out to keep the job within the server budget
    }

    public static class FabTree
    {
        public const string CadTail = ".cad.json";
        public const int MaxNodes = 5000;
        /// The LaserCAM server takes 30 MB per request; the margin is for the tables, the tree and JSON itself.
        public const long JobBudgetB64 = 27L * 1024 * 1024;
        /// The server's own limit for the 3D models and CAD data files together.
        public const long WholeBudgetB64 = 24L * 1024 * 1024;

        /// What is left for the 3D models once the nesting files and the CAD data files are counted.
        public static long StepBudget(FabResult r, ExportPackage pkg)
        {
            long cads = r.Cads.Sum(f => (long)f.B64.Length);
            long nest = pkg.Dxfs.Sum(f => (long)f.B64.Length) + pkg.BomCsv.Length + pkg.WcCsv.Length;
            return Math.Max(0, Math.Min(WholeBudgetB64 - cads, JobBudgetB64 - nest - cads));
        }
        static readonly string[] Geometry = { ".dxf", ".step", ".stp", ".pdf", CadTail };

        class Prod { public int Id, TmplId; public string Code = "", Name = ""; }
        class Cad { public string Name, B64; public List<string> Stages; }

        static bool Ends(string name, params string[] tails) { string l = (name ?? "").ToLowerInvariant(); return tails.Any(t => l.EndsWith(t)); }

        /// Attachments of the product (template + variant), newest first - `_product_attachments`.
        static List<Dictionary<string, object>> ProductAttachments(OdooClient o, Prod p)
        {
            var dom = new object[] { "|", "&", new object[] { "res_model", "=", "product.template" }, new object[] { "res_id", "=", p.TmplId }, "&", new object[] { "res_model", "=", "product.product" }, new object[] { "res_id", "=", p.Id } };
            return o.SearchRead("ir.attachment", dom, new[] { "id", "name" }, 500).OrderByDescending(a => Convert.ToInt32(a["id"])).ToList();
        }

        /// The newest CAD data file among the attachments whose content names the stages of the product - `_cad_of`.
        static Cad CadOf(OdooClient o, List<Dictionary<string, object>> atts)
        {
            foreach (var a in atts)
            {
                string name = Json.Str(a, "name");
                if (!Ends(name, CadTail)) continue;
                string b64 = OdooExport.AttachmentB64(o, Convert.ToInt32(a["id"]));
                if (b64 == "") continue;
                try
                {
                    var doc = Json.Obj(Json.Read(Encoding.UTF8.GetString(Convert.FromBase64String(b64)).TrimStart('﻿')));
                    var product = doc != null && doc.ContainsKey("product") ? Json.Obj(doc["product"]) : null;
                    var stages = product != null && product.ContainsKey("stages") ? product["stages"] as object[] : null;
                    if (stages != null) return new Cad { Name = name, B64 = b64, Stages = stages.OfType<string>().ToList() };
                }
                catch (Exception) { /* not a readable CAD data file: the next one */ }
            }
            return null;
        }

        /// The BOM of a line's product - `_child_bom`: the field of the line where Odoo has it, else by the product.
        static int ChildBom(OdooClient o, Dictionary<string, object> line, Prod child, bool hasField)
        {
            if (hasField) return Json.M2oId(line["child_bom_id"]);
            var own = o.SearchRead("mrp.bom", new object[] { new object[] { "product_id", "=", child.Id } }, new[] { "id" }, 1);
            if (own.Count > 0) return Convert.ToInt32(own[0]["id"]);
            var tmpl = o.SearchRead("mrp.bom", new object[] { new object[] { "product_tmpl_id", "=", child.TmplId }, new object[] { "product_id", "=", false } }, new[] { "id" }, 1);
            return tmpl.Count > 0 ? Convert.ToInt32(tmpl[0]["id"]) : 0;
        }

        static List<Prod> Products(OdooClient o, int[] ids)
        {
            if (ids.Length == 0) return new List<Prod>();
            var rows = o.SearchRead("product.product", new object[] { new object[] { "id", "in", ids } }, new[] { "id", "default_code", "product_tmpl_id" }, ids.Length);
            var tmplIds = rows.Select(r => Json.M2oId(r["product_tmpl_id"])).Distinct().ToArray();
            var tmpls = o.SearchRead("product.template", new object[] { new object[] { "id", "in", tmplIds } }, new[] { "id", "default_code", "name", "display_name" }, tmplIds.Length).ToDictionary(t => Convert.ToInt32(t["id"]));
            var list = new List<Prod>();
            foreach (var r in rows)
            {
                var p = new Prod { Id = Convert.ToInt32(r["id"]), TmplId = Json.M2oId(r["product_tmpl_id"]) };
                Dictionary<string, object> t;
                tmpls.TryGetValue(p.TmplId, out t);
                // the module: the variant's code, else the template's code, else the template's display name
                p.Code = Json.Str(r, "default_code");
                if (p.Code == "") p.Code = Json.Str(t, "default_code");
                if (p.Code == "") p.Code = Json.Str(t, "display_name");
                p.Name = Json.Str(t, "name");
                list.Add(p);
            }
            return list;
        }

        /// Keeps the 3D models that fit into `maxB64` (base64 characters, in the order found); the rest are named in
        /// `SkippedSteps`. The module has no such limit - this one is the LaserCAM server's limit for one job.
        public static void FitSteps(FabResult r, long maxB64)
        {
            long bytes = 0;
            var kept = new List<FabFile>();
            foreach (var f in r.Steps)
            {
                if (bytes + f.B64.Length <= maxB64) { bytes += f.B64.Length; kept.Add(f); }
                else r.SkippedSteps.Add(f.Name);
            }
            r.Steps = kept;
        }

        /// Walks every root BOM down to the last level.
        public static FabResult Walk(OdooClient o, IEnumerable<BomInfo> roots)
        {
            var res = new FabResult();
            var seenTmpl = new HashSet<int>();
            bool? lineHasChildBom = null;

            Action<Prod, int, double, double, int, string, HashSet<int>> visit = null;
            visit = (p, bomId, qty, total, level, parent, path) =>
            {
                if (res.Nodes.Count >= MaxNodes) return;
                var atts = ProductAttachments(o, p);
                var names = atts.Select(a => Json.Str(a, "name")).ToList();
                if (bomId > 0)
                    names.AddRange(o.SearchRead("ir.attachment", new object[] { new object[] { "res_model", "=", "mrp.bom" }, new object[] { "res_id", "=", bomId } }, new[] { "id", "name" }, 500).OrderByDescending(a => Convert.ToInt32(a["id"])).Select(a => Json.Str(a, "name")));
                var files = names.Where(n => Ends(n, Geometry)).ToList();
                var cad = CadOf(o, atts);
                bool nest = bomId > 0 && (cad != null ? cad.Stages.Contains("cut") : files.Any(n => Ends(n, ".dxf")));
                res.Nodes.Add(new FabNode { Code = p.Code, Name = p.Name, Qty = qty, Total = total, Level = level, Parent = parent, Make = bomId > 0, Nest = nest, Files = files });
                if (seenTmpl.Add(p.TmplId))
                {
                    if (cad != null) res.Cads.Add(new FabFile { Code = p.Code, Name = cad.Name, B64 = cad.B64 });
                    if (bomId > 0 && !nest)
                    {
                        var step = OdooExport.BomFiles(o, new BomInfo { Id = bomId, TmplId = p.TmplId, ProductId = p.Id, Code = p.Code }).FirstOrDefault(f => Ends(f.Name, ".step", ".stp"));
                        if (step != null) res.Steps.Add(new FabFile { Code = p.Code, Name = step.Name, B64 = step.B64 });
                    }
                }
                if (bomId <= 0) return;
                if (nest && !res.NestBomIds.Contains(bomId)) res.NestBomIds.Add(bomId);
                var bom = o.SearchRead("mrp.bom", new object[] { new object[] { "id", "=", bomId } }, new[] { "id", "product_qty" }, 1);
                double per = bom.Count > 0 ? Json.Num(bom[0], "product_qty") : 0;
                if (per <= 0) per = 1.0;
                List<Dictionary<string, object>> lines;
                if (lineHasChildBom != false)
                {
                    try { lines = o.SearchRead("mrp.bom.line", new object[] { new object[] { "bom_id", "=", bomId } }, new[] { "id", "sequence", "product_id", "product_qty", "child_bom_id" }, 2000); lineHasChildBom = true; }
                    catch (Exception) { if (lineHasChildBom == true) throw; lineHasChildBom = false; lines = null; }
                }
                else lines = null;
                if (lines == null) lines = o.SearchRead("mrp.bom.line", new object[] { new object[] { "bom_id", "=", bomId } }, new[] { "id", "sequence", "product_id", "product_qty" }, 2000);
                var children = Products(o, lines.Select(l => Json.M2oId(l["product_id"])).Where(i => i > 0).Distinct().ToArray()).ToDictionary(c => c.Id);
                // the order of the lines as Odoo keeps it on the BOM: by sequence, then by id
                foreach (var line in lines.OrderBy(l => Json.Num(l, "sequence")).ThenBy(l => Convert.ToInt32(l["id"])))
                {
                    Prod child;
                    if (!children.TryGetValue(Json.M2oId(line["product_id"]), out child)) continue;
                    int sub = ChildBom(o, line, child, lineHasChildBom == true);
                    if (sub > 0 && path.Contains(sub)) sub = 0;   // a BOM that contains itself: list the product, do not go round
                    double lineQty = Json.Num(line, "product_qty");
                    var next = new HashSet<int>(path);
                    if (sub > 0) next.Add(sub);
                    visit(child, sub, lineQty, total * lineQty / per, level + 1, p.Code, next);
                }
            };

            foreach (var root in roots)
            {
                int prodId = root.ProductId;
                if (prodId <= 0)
                {
                    // the BOM belongs to the template: its (first) variant, as `product_variant_id` in the module
                    var v = o.SearchRead("product.product", new object[] { new object[] { "product_tmpl_id", "=", root.TmplId } }, new[] { "id" }, 1);
                    if (v.Count > 0) prodId = Convert.ToInt32(v[0]["id"]);
                }
                var top = Products(o, new[] { prodId }).FirstOrDefault() ?? new Prod { Id = prodId, TmplId = root.TmplId, Code = root.Code, Name = root.ProductName };
                visit(top, root.Id, 1.0, 1.0, 0, "", new HashSet<int> { root.Id });
            }
            return res;
        }
    }
}
