// Runs the add-in's STEP completion (src/StepComplete.cs) on one file, for pdm/test/step-complete.test.mjs, which
// compares the result with the Node tool's (pdm/step-complete.mjs): both must write the same file.
//
//   step-complete.exe <STEP file> <file with the "components" as JSON> <root component or ""> <file to write>
//
// Prints { added, hidden, missing, convention, checked, note } as JSON.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using RouteFab.SolidWorks;

static class StepCompleteOps
{
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var latin1 = Encoding.GetEncoding(28591);
        var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string text = File.ReadAllText(args[0], latin1);
        var components = ser.DeserializeObject(File.ReadAllText(args[1], Encoding.UTF8)) as object[];
        var done = StepComplete.FromComponents(text, components, args[2]);
        File.WriteAllText(args[3], done.Text, latin1);
        Console.Out.Write(ser.Serialize(new Dictionary<string, object>
        {
            { "added", done.Added }, { "hidden", done.Hidden }, { "missing", done.Missing.Cast<object>().ToArray() },
            { "convention", done.Convention == "" ? null : done.Convention }, { "checked", done.Checked }, { "note", done.Note },
        }));
        return 0;
    }
}
