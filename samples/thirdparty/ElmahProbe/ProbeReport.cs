using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Web;

namespace ThirdPartyProbe
{
    // What a third-party sample's page shows: each step's result on a line of its own, or the exception it ended with
    // (the outer one and the innermost), so that a request of the page tells how far the component gets. The same file
    // in every sample of samples/thirdparty.
    public sealed class ProbeReport
    {
        readonly StringBuilder html = new StringBuilder();

        public void Step(string title, Func<object> step)
        {
            string result;
            try { result = "ok: " + Convert.ToString(step()); }
            catch (Exception ex)
            {
                var inner = ex;
                while (inner.InnerException != null) inner = inner.InnerException;
                result = "FAILED: " + ex.GetType().FullName + ": " + ex.Message +
                         (ReferenceEquals(inner, ex) ? "" : " / innermost " + inner.GetType().FullName + ": " + inner.Message);
            }
            html.Append("<p class=\"step\"><b>" + HttpUtility.HtmlEncode(title) + "</b> = " + HttpUtility.HtmlEncode(result) + "</p>\n");
        }

        // The assembly a type is loaded from: its name and version, and the framework it was built for (which of the
        // package's builds the application runs: ".NETFramework,Version=v4.5" or ".NETStandard,Version=v2.0").
        public static string AssemblyOf(Type type)
        {
            var assembly = type.Assembly;
            var target = assembly.GetCustomAttributes(typeof(TargetFrameworkAttribute), false).Cast<TargetFrameworkAttribute>().FirstOrDefault();
            return assembly.GetName().Name + " " + assembly.GetName().Version + " (" + (target != null ? target.FrameworkName : "no target framework attribute") + ")";
        }

        public override string ToString() { return html.ToString(); }
    }
}
