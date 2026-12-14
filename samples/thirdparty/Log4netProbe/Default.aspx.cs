using System;
using System.IO;
using System.Linq;
using System.Web.UI;
using log4net;
using log4net.Appender;
using log4net.Config;
using ThirdPartyProbe;

namespace Log4netProbe
{
    // log4net the usual way: configured from web.config's log4net section (XmlConfigurator), a rolling file appender in
    // App_Data and a memory appender; the page logs at each level and reads both back (the layout's pattern, the levels
    // the threshold lets through, the context's properties).
    public partial class Default : Page
    {
        protected System.Web.UI.WebControls.Literal litReport;
        static readonly ILog log = LogManager.GetLogger(typeof(Default));

        protected void Page_Load(object sender, EventArgs e)
        {
            var report = new ProbeReport();
            report.Step("Provider assembly", () => ProbeReport.AssemblyOf(typeof(ILog)));
            report.Step("XmlConfigurator.Configure (web.config)", () =>
            {
                XmlConfigurator.Configure();
                return string.Join(", ", LogManager.GetRepository().GetAppenders().Select(a => a.Name + " " + a.GetType().Name));
            });
            report.Step("Logging at each level", () =>
            {
                ThreadContext.Properties["user"] = "probe";
                log.Debug("debug message");
                log.Info("info message");
                log.Warn("warn message");
                log.Error("error message", new InvalidOperationException("probe"));
                return "IsDebugEnabled=" + log.IsDebugEnabled + ", IsInfoEnabled=" + log.IsInfoEnabled;
            });
            report.Step("Memory appender's events", () =>
            {
                var memory = LogManager.GetRepository().GetAppenders().OfType<MemoryAppender>().Single();
                var events = memory.GetEvents();
                memory.Clear();
                return string.Join(" | ", events.Select(x => x.Level + " " + x.LoggerName + " " + x.RenderedMessage + " user=" + x.LookupProperty("user")));
            });
            report.Step("File appender's file (its last lines)", () =>
            {
                LogManager.GetRepository().GetAppenders().OfType<FileAppender>().ToList().ForEach(a => a.ImmediateFlush = true);
                var path = Server.MapPath("~/App_Data/probe.log");
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
                var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Where(l => l.Contains(" - ")).ToArray();
                // the date and the thread vary: the level, the logger and the message from the pattern
                return string.Join(" | ", lines.Skip(Math.Max(0, lines.Length - 3)).Select(l => l.Substring(l.IndexOf(']') + 1).Trim()));
            });
            litReport.Text = report.ToString();
        }
    }
}
