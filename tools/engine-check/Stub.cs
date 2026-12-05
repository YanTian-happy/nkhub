using System.IO;
using System.Web.Script.Serialization;
namespace NkHub
{
    public static class Store
    {
        public static JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public static string ReadStaticText(string f)
        {
            string p = Path.Combine(@"F:\奶块中枢\build\data", f);
            return File.Exists(p) ? File.ReadAllText(p, System.Text.Encoding.UTF8) : null;
        }
    }
}
