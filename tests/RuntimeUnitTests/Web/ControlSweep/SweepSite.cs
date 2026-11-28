using System.Text;

namespace FrameworkOnCore.Runtime.Tests.Web.ControlSweep;

/// <summary>
/// The control sweep's site (ControlSweepTests): the same folder on IIS (the golden's recorder, record.ps1) and on the port
/// (PortServer). Every case is a page of its own (SweepCatalog: one control, its properties declared in the markup as an
/// application declares them, through the page parser), compiled by the server (IIS's .NET Framework 4.8 compiler, C# 5;
/// the port's). The pages inherit App_Code's SweepPage: it binds a data control to the fixed products (SweepData) on the
/// first request, logs the events the control raises, and writes the view state it saved as text after the page (the
/// encoded __VIEWSTATE is the machine key's; what it holds must be the same).
/// </summary>
static class SweepSite
{
    public const string WebConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <appSettings>
            <!-- Validators' scripts as WebResource.axd (no jQuery mapping to register), as many applications have it. -->
            <add key="ValidationSettings:UnobtrusiveValidationMode" value="None" />
          </appSettings>
          <system.web>
            <compilation debug="false" targetFramework="4.8" />
            <httpRuntime targetFramework="4.8" />
            <!-- The same numbers and dates wherever it runs (the server's culture otherwise). -->
            <globalization culture="en-US" uiCulture="en-US" />
            <customErrors mode="Off" />
            <!-- The login controls' provider: users in memory (App_Code/SweepMembership.cs), no database. -->
            <membership defaultProvider="Sweep">
              <providers>
                <clear />
                <add name="Sweep" type="SweepMembership" />
              </providers>
            </membership>
          </system.web>
        </configuration>
        """;

    /// <summary>The pages' base class, the data and the view state's description (C# 5: IIS compiles App_Code with .NET Framework's compiler).</summary>
    public const string SweepPage = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Drawing;
        using System.Globalization;
        using System.Linq;
        using System.Reflection;
        using System.Text;
        using System.Web;
        using System.Web.UI;
        using System.Web.UI.WebControls;

        /// <summary>
        /// A sweep page: its control is "c". Before the controls' Init, every event of the control whose handler takes
        /// (object, EventArgs) is given one that logs it (its name, its arguments' simple properties); on the first request a
        /// data control without a data source control is bound to the products (a list control only without items of its
        /// own, or appending them); after the page, the log and the saved state as text.
        /// </summary>
        public class SweepPage : Page
        {
            readonly List<string> log = new List<string>();
            string saved = "(none)";
            Control probed;

            public void Log(string line) { log.Add(line); }

            protected override void OnPreInit(EventArgs e)
            {
                base.OnPreInit(e);
                probed = FindControl("c");
                if (probed == null) return;
                MethodInfo handle = typeof(SweepRecorder).GetMethod("Handle");
                foreach (EventInfo info in probed.GetType().GetEvents(BindingFlags.Public | BindingFlags.Instance).OrderBy(i => i.Name, StringComparer.Ordinal))
                {
                    if (info.Name == "Disposed" || info.Name == "Unload") continue;
                    MethodInfo invoke = info.EventHandlerType.GetMethod("Invoke");
                    ParameterInfo[] parameters = invoke.GetParameters();
                    if (invoke.ReturnType != typeof(void) || parameters.Length != 2 || !typeof(EventArgs).IsAssignableFrom(parameters[1].ParameterType)) continue;
                    info.AddEventHandler(probed, Delegate.CreateDelegate(info.EventHandlerType, new SweepRecorder(this, info.Name), handle));
                }
            }

            protected override void OnLoad(EventArgs e)
            {
                base.OnLoad(e);
                if (IsPostBack || probed == null) return;
                bool bindable = (probed is BaseDataBoundControl && !(probed is HierarchicalDataBoundControl) && !(probed is AdRotator))
                    || probed is Repeater || probed is BaseDataList;
                ListControl list = probed as ListControl;
                if (list != null && list.Items.Count > 0 && !list.AppendDataBoundItems) bindable = false;
                if (!bindable) return;
                PropertyInfo id = Property(probed.GetType(), "DataSourceID");
                if (id != null && !string.IsNullOrEmpty((string)id.GetValue(probed, null))) return;
                try
                {
                    Property(probed.GetType(), "DataSource").SetValue(probed, SweepData.Products(), null);
                    probed.DataBind();
                }
                catch (Exception error) { Log("DataBind -> " + error.GetType().FullName + ": " + error.Message); }
            }

            /// <summary>
            /// What an application's handler of a data control's event does: the new page, edit, selected index or mode
            /// taken (NewPageIndex, NewEditIndex, NewItemIndex, NewSelectedIndex, NewMode), an edit canceled, a sort (the
            /// products in its order), a DataList's edit, cancel and select commands; then the control bound again.
            /// </summary>
            public void Act(string name, EventArgs e)
            {
                if (probed == null || IsCallback) return;
                Type type = probed.GetType();
                bool bind = false;
                try
                {
                    PropertyInfo value;
                    if ((value = Property(e.GetType(), "NewPageIndex")) != null && Property(type, "PageIndex") != null && name.EndsWith("Changing"))
                    {
                        Property(type, "PageIndex").SetValue(probed, value.GetValue(e, null), null);
                        bind = true;
                    }
                    else if ((value = Property(e.GetType(), "NewEditIndex") ?? (name == "ItemEditing" ? Property(e.GetType(), "NewItemIndex") : null)) != null)
                    {
                        Property(type, "EditIndex").SetValue(probed, value.GetValue(e, null), null);
                        bind = true;
                    }
                    else if (name == "RowCancelingEdit" || (name == "ItemCanceling" && probed is ListView))
                    {
                        Property(type, "EditIndex").SetValue(probed, -1, null);
                        bind = true;
                    }
                    else if ((value = Property(e.GetType(), "NewSelectedIndex")) != null)
                    {
                        Property(type, "SelectedIndex").SetValue(probed, value.GetValue(e, null), null);
                        bind = true;
                    }
                    else if ((value = Property(e.GetType(), "NewMode")) != null)
                    {
                        type.GetMethod("ChangeMode").Invoke(probed, new object[] { value.GetValue(e, null) });
                        bind = true;
                    }
                    else if (name == "Sorting")
                    {
                        string expression = (string)Property(e.GetType(), "SortExpression").GetValue(e, null);
                        bool descending = e is GridViewSortEventArgs && ((GridViewSortEventArgs)e).SortDirection == SortDirection.Descending;
                        PropertyInfo key = typeof(SweepData.Product).GetProperty(expression ?? "");
                        IEnumerable<SweepData.Product> products = SweepData.Products();
                        if (key != null) products = descending ? products.OrderByDescending(p => key.GetValue(p, null)) : products.OrderBy(p => key.GetValue(p, null));
                        Property(type, "DataSource").SetValue(probed, products.ToList(), null);
                        probed.DataBind();
                        return;
                    }
                    else if (probed is DataList && e is DataListCommandEventArgs)
                    {
                        DataList list = (DataList)probed;
                        DataListCommandEventArgs command = (DataListCommandEventArgs)e;
                        if (name == "EditCommand") { list.EditItemIndex = command.Item.ItemIndex; bind = true; }
                        else if (name == "CancelCommand") { list.EditItemIndex = -1; bind = true; }
                    }
                    if (bind)
                    {
                        Property(type, "DataSource").SetValue(probed, SweepData.Products(), null);
                        probed.DataBind();
                    }
                }
                catch (Exception error) { Log(name + " handler -> " + (error.InnerException ?? error).GetType().FullName + ": " + (error.InnerException ?? error).Message); }
            }

            static PropertyInfo Property(Type type, string name)
            {
                return type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name == name).OrderBy(p => p.DeclaringType == type ? 0 : 1).FirstOrDefault();
            }

            protected override void SavePageStateToPersistenceMedium(object state)
            {
                saved = SweepState.Describe(state);
                base.SavePageStateToPersistenceMedium(state);
            }

            protected override void Render(HtmlTextWriter writer)
            {
                base.Render(writer);
                writer.Write("\n<!--sweep-log\n");
                writer.Write("IsPostBack=" + IsPostBack + "\n");
                if (IsPostBack && Validators.Count > 0)
                {
                    string valid;
                    try { valid = IsValid.ToString(); } catch (HttpException) { valid = "(not validated)"; }
                    writer.Write("IsValid=" + valid + "\n");
                }
                foreach (string line in log) writer.Write(line.Replace("--", "- -") + "\n");
                writer.Write("-->\n<!--sweep-state\n" + saved.Replace("--", "- -") + "\n-->\n");
            }
        }

        public class SweepRecorder
        {
            readonly SweepPage page;
            readonly string name;

            public SweepRecorder(SweepPage page, string name) { this.page = page; this.name = name; }

            public void Handle(object sender, EventArgs e)
            {
                page.Log(name + Describe(e));
                page.Act(name, e);
            }

            static string Describe(EventArgs e)
            {
                if (e == null || e.GetType() == typeof(EventArgs)) return "";
                StringBuilder text = new StringBuilder(" " + e.GetType().Name);
                foreach (PropertyInfo property in e.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    Type type = property.PropertyType;
                    if (property.GetIndexParameters().Length > 0 || !(type.IsPrimitive || type.IsEnum || type == typeof(string))) continue;
                    object value;
                    try { value = property.GetValue(e, null); } catch (Exception error) { value = "(" + (error.InnerException ?? error).GetType().Name + ")"; }
                    text.Append(" ").Append(property.Name).Append("=").Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                }
                return text.ToString();
            }
        }

        /// <summary>The products every data control is bound to.</summary>
        public static class SweepData
        {
            public class Product
            {
                public int Code { get; set; }
                public string Name { get; set; }
                public decimal Price { get; set; }
                public bool Available { get; set; }
                public DateTime Added { get; set; }
                public string Url { get; set; }
            }

            public static List<Product> Products()
            {
                return new List<Product>
                {
                    new Product { Code = 1, Name = "Apple", Price = 1.5m, Available = true, Added = new DateTime(2024, 1, 2), Url = "~/p/1.aspx" },
                    new Product { Code = 2, Name = "Banana <b>&</b>", Price = 0.25m, Available = false, Added = new DateTime(2024, 2, 29, 13, 45, 0), Url = "http://example.com/p?id=2&x=y" },
                    new Product { Code = 3, Name = "Cherry \"red\" 'sweet'", Price = 1234.5m, Available = true, Added = new DateTime(2023, 12, 31), Url = "" },
                    new Product { Code = 4, Name = "\u65e5\u672c\u8336", Price = 0m, Available = false, Added = new DateTime(2024, 5, 15), Url = "p/4.aspx" },
                    new Product { Code = 5, Name = null, Price = -2m, Available = true, Added = new DateTime(2000, 1, 1), Url = null },
                };
            }
        }

        /// <summary>
        /// The page's saved state (control state and view state, before it is encoded) as text: the tree of pairs, triplets,
        /// lists and dictionaries the controls saved, one value per line, indented; a dictionary's keys in order (a Hashtable's
        /// order is the hash codes', which .NET randomizes). As WebControlsProbe's ProbeState.
        /// </summary>
        public static class SweepState
        {
            public static string Describe(object state)
            {
                StringBuilder text = new StringBuilder();
                Write(text, state, 0);
                return text.ToString().TrimEnd('\n');
            }

            static void Write(StringBuilder text, object value, int depth)
            {
                string indent = new string(' ', depth * 2);
                if (value == null) { text.Append(indent).Append("null\n"); return; }
                Pair pair = value as Pair;
                if (pair != null)
                {
                    text.Append(indent).Append("Pair\n");
                    Write(text, pair.First, depth + 1);
                    Write(text, pair.Second, depth + 1);
                    return;
                }
                Triplet triplet = value as Triplet;
                if (triplet != null)
                {
                    text.Append(indent).Append("Triplet\n");
                    Write(text, triplet.First, depth + 1);
                    Write(text, triplet.Second, depth + 1);
                    Write(text, triplet.Third, depth + 1);
                    return;
                }
                string s = value as string;
                if (s != null) { text.Append(indent).Append('"').Append(s.Replace("\r", "\\r").Replace("\n", "\\n")).Append("\"\n"); return; }
                IndexedString indexed = value as IndexedString;
                if (indexed != null) { text.Append(indent).Append("IndexedString \"").Append(indexed.Value).Append("\"\n"); return; }
                byte[] bytes = value as byte[];
                if (bytes != null) { text.Append(indent).Append("bytes[").Append(bytes.Length).Append("]\n"); return; }
                IDictionary dictionary = value as IDictionary;
                if (dictionary != null)
                {
                    text.Append(indent).Append(value.GetType().Name).Append('(').Append(dictionary.Count).Append(")\n");
                    foreach (object key in dictionary.Keys.Cast<object>().OrderBy(k => Convert.ToString(k, CultureInfo.InvariantCulture), StringComparer.Ordinal))
                    {
                        text.Append(indent).Append("  key ").Append(Convert.ToString(key, CultureInfo.InvariantCulture)).Append('\n');
                        Write(text, dictionary[key], depth + 2);
                    }
                    return;
                }
                IList list = value as IList;
                if (list != null)
                {
                    text.Append(indent).Append(value.GetType().Name).Append('(').Append(list.Count).Append(")\n");
                    foreach (object item in list) Write(text, item, depth + 1);
                    return;
                }
                Type type = value as Type;
                if (type != null) { text.Append(indent).Append("type ").Append(type.FullName).Append('\n'); return; }
                if (value is Color)
                {
                    Color color = (Color)value;
                    text.Append(indent).Append("Color ").Append(color.IsNamedColor ? color.Name : "#" + color.ToArgb().ToString("X8", CultureInfo.InvariantCulture)).Append('\n');
                    return;
                }
                if (value is Unit) { text.Append(indent).Append("Unit ").Append(((Unit)value).ToString(CultureInfo.InvariantCulture)).Append('\n'); return; }
                if (value is FontUnit) { text.Append(indent).Append("FontUnit ").Append(((FontUnit)value).ToString(CultureInfo.InvariantCulture)).Append('\n'); return; }
                text.Append(indent).Append(value.GetType().Name).Append(' ').Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\n');
            }
        }
        """;

    /// <summary>
    /// Users in memory for the login controls (no database): one user, alice; nothing is stored (a user created, a password
    /// changed: the same answer each time).
    /// </summary>
    public const string SweepMembership = """
        using System;
        using System.Web.Security;

        public class SweepMembership : MembershipProvider
        {
            static MembershipUser Alice(string provider)
            {
                return new MembershipUser(provider, "alice", "alice", "alice@example.com", "Colour?", "", true, false,
                    new DateTime(2024, 1, 1), new DateTime(2024, 1, 2), new DateTime(2024, 1, 3), new DateTime(2024, 1, 4), new DateTime(2000, 1, 1));
            }

            public override string ApplicationName { get { return "/"; } set { } }
            public override bool EnablePasswordReset { get { return true; } }
            public override bool EnablePasswordRetrieval { get { return false; } }
            public override int MaxInvalidPasswordAttempts { get { return 5; } }
            public override int MinRequiredNonAlphanumericCharacters { get { return 1; } }
            public override int MinRequiredPasswordLength { get { return 6; } }
            public override int PasswordAttemptWindow { get { return 10; } }
            public override MembershipPasswordFormat PasswordFormat { get { return MembershipPasswordFormat.Hashed; } }
            public override string PasswordStrengthRegularExpression { get { return ""; } }
            public override bool RequiresQuestionAndAnswer { get { return true; } }
            public override bool RequiresUniqueEmail { get { return false; } }

            public override bool ValidateUser(string username, string password) { return username == "alice" && password == "secret!1"; }
            public override bool ChangePassword(string username, string oldPassword, string newPassword) { return ValidateUser(username, oldPassword); }
            public override bool ChangePasswordQuestionAndAnswer(string username, string password, string newPasswordQuestion, string newPasswordAnswer) { return false; }
            public override MembershipUser CreateUser(string username, string password, string email, string passwordQuestion, string passwordAnswer, bool isApproved, object providerUserKey, out MembershipCreateStatus status)
            {
                status = username == "alice" ? MembershipCreateStatus.DuplicateUserName : MembershipCreateStatus.Success;
                return status == MembershipCreateStatus.Success ? Alice(Name) : null;
            }
            public override bool DeleteUser(string username, bool deleteAllRelatedData) { return false; }
            public override MembershipUserCollection FindUsersByEmail(string emailToMatch, int pageIndex, int pageSize, out int totalRecords) { totalRecords = 0; return new MembershipUserCollection(); }
            public override MembershipUserCollection FindUsersByName(string usernameToMatch, int pageIndex, int pageSize, out int totalRecords) { totalRecords = 0; return new MembershipUserCollection(); }
            public override MembershipUserCollection GetAllUsers(int pageIndex, int pageSize, out int totalRecords) { totalRecords = 0; return new MembershipUserCollection(); }
            public override int GetNumberOfUsersOnline() { return 0; }
            public override string GetPassword(string username, string answer) { throw new NotSupportedException(); }
            public override MembershipUser GetUser(string username, bool userIsOnline) { return username == "alice" ? Alice(Name) : null; }
            public override MembershipUser GetUser(object providerUserKey, bool userIsOnline) { return "alice".Equals(providerUserKey) ? Alice(Name) : null; }
            public override string GetUserNameByEmail(string email) { return email == "alice@example.com" ? "alice" : null; }
            public override string ResetPassword(string username, string answer) { return "reset!1"; }
            public override bool UnlockUser(string userName) { return false; }
            public override void UpdateUser(MembershipUser user) { }
        }
        """;

    /// <summary>The site's files (path: text): the configuration, App_Code, the site map, and every case's page.</summary>
    public static IEnumerable<(string Path, string Text)> Files(IReadOnlyList<SweepCase> cases)
    {
        yield return ("web.config", WebConfig);
        yield return ("App_Code/SweepPage.cs", SweepPage);
        yield return ("App_Code/SweepMembership.cs", SweepMembership);
        yield return ("default.aspx", "<%@ Page Language=\"C#\" %>\r\n<!DOCTYPE html>\r\n<html><body>sweep</body></html>\r\n");
        yield return ("Web.sitemap", SiteMap(cases));
        foreach (var sweepCase in cases) yield return (sweepCase.Page, sweepCase.Markup);
    }

    /// <summary>
    /// The site map: Home, a section, and under it one node for each page of a control that shows the site map (SiteMapPath:
    /// its page is the current node).
    /// </summary>
    static string SiteMap(IReadOnlyList<SweepCase> cases)
    {
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<siteMap xmlns=\"http://schemas.microsoft.com/AspNet/SiteMap-File-1.0\">\r\n");
        text.Append("  <siteMapNode url=\"~/default.aspx\" title=\"Home\" description=\"The home page\">\r\n");
        text.Append("    <siteMapNode url=\"~/section.aspx\" title=\"Section &lt;&amp;&gt;\" description=\"A section\">\r\n");
        foreach (var sweepCase in cases.Where(c => c.UsesSiteMap))
            text.Append("      <siteMapNode url=\"~/").Append(sweepCase.Page).Append("\" title=\"Current page\" description=\"This page\" />\r\n");
        text.Append("    </siteMapNode>\r\n  </siteMapNode>\r\n</siteMap>\r\n");
        return text.ToString();
    }

    public static void Write(string root, IReadOnlyList<SweepCase> cases)
    {
        foreach (var (path, text) in Files(cases))
        {
            var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(true));
        }
    }
}
