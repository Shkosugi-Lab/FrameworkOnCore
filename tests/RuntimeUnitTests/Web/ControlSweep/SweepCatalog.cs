using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Web.UI;
using System.Web.UI.HtmlControls;
using System.Web.UI.WebControls;

namespace FrameworkOnCore.Runtime.Tests.Web.ControlSweep;

/// <summary>One page of the sweep: a control with the attributes its markup declares.</summary>
public sealed record SweepCase(string Control, string Name, string Page, string Markup, bool UsesSiteMap, string Property);

/// <summary>
/// A control of the sweep: its type, its tag, what every one of its pages declares (Base: attributes, Inner: content,
/// Prefix: controls before it), and the pairs of settings whose interaction is known (each a list of Name=Value, separated by |; "#bind"
/// leaves the static content out: a list control bound to the products).
/// </summary>
public sealed record SweepControl(string Name, Type Type, string Tag, string Base = "", string Inner = "", string Prefix = "", string[] Pairs = null, bool SiteMap = false, string Host = null)
{
    // Host: the markup of the control ("c") an item or a field is declared in, "{item}" where it goes (a GridView's
    // field, a Menu's item, a list's item): the swept type is the item's.

    public bool Html => !Tag.StartsWith("asp:", StringComparison.Ordinal);
}

/// <summary>
/// The sweep's cases, made mechanically from the controls' types (the port's: the same public API as .NET Framework's,
/// which WebControlsParity's API layer holds it to): for each control its (default) page; every public property the markup
/// can set (writable, browsable, serialized by the designer; simple types: strings, numbers, booleans, enums, Unit, Color,
/// FontUnit, DateTime, char, string[]) at the values of its kind (SweepValues); the sub-properties of its Font, of its
/// styles (HeaderStyle-BackColor...) and of its PagerSettings; and the hand-listed pairs. One property at a time.
/// </summary>
public static class SweepCatalog
{
    const string Items = """<asp:ListItem Value="1">One</asp:ListItem><asp:ListItem Value="2" Selected="True">Two</asp:ListItem><asp:ListItem Value="3">Three &amp; more</asp:ListItem>""";
    const string Validated = """<asp:TextBox ID="v" runat="server" />""";
    const string Grid = """<asp:GridView ID="c" runat="server" AutoGenerateColumns="False" DataKeyNames="Code"><Columns><asp:BoundField DataField="Code" HeaderText="Code" />{item}</Columns></asp:GridView>""";

    /// <summary>The controls, in the order real applications use them (the README's priority).</summary>
    public static readonly SweepControl[] Controls =
    {
        new("TextBox", typeof(TextBox), "asp:TextBox", Pairs: new[]
        {
            "TextMode=MultiLine|Rows=3|Columns=20", "TextMode=MultiLine|Text=line 1&#13;&#10;line 2", "TextMode=Password|Text=secret",
            "ReadOnly=True|Text=read only", "Enabled=False|Text=disabled", "AutoPostBack=True|CausesValidation=True|ValidationGroup=g1",
            "MaxLength=5|TextMode=MultiLine", "TextMode=Email|Text=a@example.com", "TextMode=Number|Text=12", "TextMode=Date|Text=2024-05-15",
            "EnableViewState=False|Text=no state", "Visible=False|Text=hidden",
        }),
        new("Label", typeof(Label), "asp:Label", Base: "Text=Label text", Prefix: Validated, Pairs: new[]
        {
            "AssociatedControlID=v|AccessKey=k", "Enabled=False|CssClass=x", "Text=|ToolTip=tip", "AssociatedControlID=v|Text=",
        }),
        new("Literal", typeof(Literal), "asp:Literal", Base: "Text=<b>literal</b> &amp;", Pairs: new[] { "Mode=Encode|Text=<i>x</i>", "Mode=Transform|EnableViewState=False" }),
        new("HyperLink", typeof(HyperLink), "asp:HyperLink", Base: "Text=link|NavigateUrl=~/target.aspx", Pairs: new[]
        {
            "ImageUrl=~/img.png|Text=image link", "ImageUrl=~/img.png|ImageWidth=10px|ImageHeight=20px", "NavigateUrl=|Enabled=False",
            "Target=_blank|ToolTip=new window", "Text=|ImageUrl=",
        }),
        new("Button", typeof(Button), "asp:Button", Base: "Text=Go", Pairs: new[]
        {
            "UseSubmitBehavior=False|OnClientClick=return confirm('sure?');", "CausesValidation=False|ValidationGroup=g1", "PostBackUrl=~/x.aspx|UseSubmitBehavior=False",
            "Enabled=False|UseSubmitBehavior=False", "CommandName=Pick|CommandArgument=7", "OnClientClick=return false|CausesValidation=False",
        }),
        new("LinkButton", typeof(LinkButton), "asp:LinkButton", Base: "Text=Go", Pairs: new[]
        {
            "Enabled=False|OnClientClick=alert(1);", "PostBackUrl=~/x.aspx|CausesValidation=False", "CausesValidation=False|OnClientClick=return true;",
            "CommandName=Pick|CommandArgument=7", "ValidationGroup=g1|CausesValidation=True",
        }),
        new("ImageButton", typeof(ImageButton), "asp:ImageButton", Base: "ImageUrl=~/img.png", Pairs: new[]
        {
            "Enabled=False|AlternateText=go", "PostBackUrl=~/x.aspx|CausesValidation=False", "GenerateEmptyAlternateText=True|AlternateText=",
            "CommandName=Pick|CommandArgument=7",
        }),
        new("Image", typeof(System.Web.UI.WebControls.Image), "asp:Image", Base: "ImageUrl=~/img.png", Pairs: new[]
        {
            "GenerateEmptyAlternateText=True|AlternateText=", "DescriptionUrl=~/d.aspx|AlternateText=alt", "ImageUrl=|AlternateText=none",
            "Width=10px|Height=20px|BorderWidth=1px",
        }),
        new("CheckBox", typeof(CheckBox), "asp:CheckBox", Base: "Text=Check", Pairs: new[]
        {
            "Checked=True|AutoPostBack=True", "TextAlign=Left|Text=", "Enabled=False|Checked=True", "EnableViewState=False|Checked=True",
            "CssClass=k|ToolTip=tip|AccessKey=q",
        }),
        new("RadioButton", typeof(RadioButton), "asp:RadioButton", Base: "Text=Radio|GroupName=g", Pairs: new[]
        {
            "Checked=True|GroupName=g2", "GroupName=|Checked=True", "AutoPostBack=True|Checked=False", "Enabled=False|Checked=True",
        }),
        new("DropDownList", typeof(DropDownList), "asp:DropDownList", Inner: Items, Pairs: new[]
        {
            "AutoPostBack=True|CausesValidation=True", "#bind|DataTextField=Name|DataValueField=Code", "#bind|DataTextField=Name|DataTextFormatString=[{0}]",
            "AppendDataBoundItems=True|DataTextField=Name|DataValueField=Code", "#bind|DataTextField=Price|DataTextFormatString={0:C}|DataValueField=Code",
            "#bind|SelectedValue=3|DataTextField=Name|DataValueField=Code", "Enabled=False|SelectedIndex=2", "EnableViewState=False|SelectedIndex=0",
        }),
        new("ListBox", typeof(ListBox), "asp:ListBox", Inner: Items, Pairs: new[]
        {
            "SelectionMode=Multiple|Rows=5", "#bind|DataTextField=Name|DataValueField=Code|SelectionMode=Multiple", "AutoPostBack=True|SelectionMode=Multiple",
        }),
        new("CheckBoxList", typeof(CheckBoxList), "asp:CheckBoxList", Inner: Items, Pairs: new[]
        {
            "RepeatLayout=Flow|RepeatDirection=Horizontal", "RepeatLayout=Table|RepeatDirection=Horizontal|RepeatColumns=2", "RepeatLayout=UnorderedList|RepeatDirection=Vertical",
            "RepeatLayout=OrderedList|TextAlign=Left", "RepeatColumns=2|RepeatDirection=Vertical", "TextAlign=Left|RepeatLayout=Flow",
            "#bind|DataTextField=Name|DataValueField=Code", "AutoPostBack=True|RepeatLayout=Flow", "CellPadding=3|CellSpacing=2|RepeatColumns=2",
        }),
        new("RadioButtonList", typeof(RadioButtonList), "asp:RadioButtonList", Inner: Items, Pairs: new[]
        {
            "RepeatLayout=Flow|RepeatDirection=Horizontal", "RepeatLayout=Table|RepeatDirection=Horizontal|RepeatColumns=2", "RepeatLayout=UnorderedList|TextAlign=Left",
            "RepeatLayout=OrderedList|TextAlign=Left", "#bind|DataTextField=Name|DataValueField=Code", "AutoPostBack=True|RepeatLayout=Flow",
        }),
        new("BulletedList", typeof(BulletedList), "asp:BulletedList", Inner: Items, Pairs: new[]
        {
            "DisplayMode=LinkButton|BulletStyle=Numbered", "DisplayMode=HyperLink|Target=_blank", "BulletStyle=CustomImage|BulletImageUrl=~/img.png",
            "FirstBulletNumber=3|BulletStyle=Numbered", "DisplayMode=LinkButton|CausesValidation=True|ValidationGroup=g1", "#bind|DataTextField=Name|DataValueField=Url|DisplayMode=HyperLink",
        }),
        new("Panel", typeof(Panel), "asp:Panel", Inner: """Inside <asp:Label ID="pl" runat="server" Text="in panel" />""", Pairs: new[]
        {
            "GroupingText=Group|ScrollBars=Auto", "DefaultButton=pb|Direction=RightToLeft", "BackImageUrl=~/img.png|HorizontalAlign=Center",
            "Wrap=False|Width=100px", "Enabled=False|GroupingText=g",
        }, Prefix: """<asp:Button ID="pb" runat="server" Text="Panel button" />"""),
        new("HiddenField", typeof(HiddenField), "asp:HiddenField", Base: "Value=v"),
        new("RequiredFieldValidator", typeof(RequiredFieldValidator), "asp:RequiredFieldValidator", Base: "ControlToValidate=v|ErrorMessage=Required!", Prefix: Validated, Pairs: new[]
        {
            "Display=Dynamic|EnableClientScript=False", "Display=None|ErrorMessage=only in the summary", "SetFocusOnError=True|Display=Static",
            "Text=*|ErrorMessage=Long message", "InitialValue=x|Display=Dynamic", "ValidationGroup=g1|EnableClientScript=True", "Enabled=False|Display=Dynamic",
        }),
        new("RegularExpressionValidator", typeof(RegularExpressionValidator), "asp:RegularExpressionValidator", Base: @"ControlToValidate=v|ErrorMessage=Digits only|ValidationExpression=\d+", Prefix: Validated, Pairs: new[]
        {
            "Display=Dynamic|EnableClientScript=False", @"ValidationExpression=^[a-z]{2,}$|Text=letters", "Display=None|SetFocusOnError=True",
        }),
        new("CompareValidator", typeof(CompareValidator), "asp:CompareValidator", Base: "ControlToValidate=v|ErrorMessage=Not equal|ValueToCompare=5|Type=Integer", Prefix: Validated + """<asp:TextBox ID="w" runat="server" />""", Pairs: new[]
        {
            "Operator=DataTypeCheck|Type=Date", "Operator=GreaterThan|Type=Currency|ValueToCompare=1.50", "ControlToCompare=w|ValueToCompare=", "Type=Double|Operator=LessThanEqual",
            "Display=Dynamic|EnableClientScript=False",
        }),
        new("RangeValidator", typeof(RangeValidator), "asp:RangeValidator", Base: "ControlToValidate=v|ErrorMessage=Out of range|MinimumValue=1|MaximumValue=9|Type=Integer", Prefix: Validated, Pairs: new[]
        {
            "Type=Date|MinimumValue=2024-01-01|MaximumValue=2024-12-31", "Type=String|MinimumValue=b|MaximumValue=m", "Type=Currency|MinimumValue=1.00|MaximumValue=9.99",
            "Display=Dynamic|EnableClientScript=False",
        }),
        new("CustomValidator", typeof(CustomValidator), "asp:CustomValidator", Base: "ControlToValidate=v|ErrorMessage=Custom", Prefix: Validated, Pairs: new[]
        {
            "ClientValidationFunction=check|ValidateEmptyText=True", "ControlToValidate=|ClientValidationFunction=check", "Display=Dynamic|EnableClientScript=False",
        }),
        new("ValidationSummary", typeof(ValidationSummary), "asp:ValidationSummary", Prefix: Validated + """<asp:RequiredFieldValidator ID="rv" runat="server" ControlToValidate="v" ErrorMessage="Name is required" Text="*" /><asp:RequiredFieldValidator ID="rw" runat="server" ControlToValidate="v" ErrorMessage="Hidden message" Display="None" />""", Pairs: new[]
        {
            "DisplayMode=List|ShowMessageBox=True", "HeaderText=Fix these:|DisplayMode=SingleParagraph", "ShowSummary=False|ShowMessageBox=True",
            "ValidationGroup=g1|ShowModelStateErrors=False", "EnableClientScript=False|DisplayMode=BulletList",
        }),
        new("GridView", typeof(GridView), "asp:GridView", Pairs: new[]
        {
            "AllowPaging=True|PageSize=2", "AllowSorting=True|AutoGenerateColumns=True", "AutoGenerateSelectButton=True|SelectedIndex=1", "AutoGenerateEditButton=True|EditIndex=1|DataKeyNames=Code",
            "AutoGenerateDeleteButton=True|DataKeyNames=Code", "ShowFooter=True|ShowHeader=False", "EnableSortingAndPagingCallbacks=True|AllowPaging=True|AllowSorting=True|PageSize=2",
            "AllowPaging=True|PageSize=2|PagerSettings-Mode=NumericFirstLast|PageIndex=1", "UseAccessibleHeader=True|Caption=Products", "EnableViewState=False|AllowPaging=True|PageSize=2",
            "AllowPaging=True|PageSize=2|PagerSettings-Position=TopAndBottom", "AllowSorting=True|AllowPaging=True|PageSize=2", "AutoGenerateSelectButton=True|DataKeyNames=Code|SelectedIndex=0",
            "AutoGenerateColumns=False|ShowHeaderWhenEmpty=True", "AutoGenerateEditButton=True|DataKeyNames=Code", "AllowSorting=True|EnableViewState=False",
        }),
        new("Repeater", typeof(Repeater), "asp:Repeater", Inner: """<HeaderTemplate><ul></HeaderTemplate><ItemTemplate><li><%# Eval("Name") %> <asp:LinkButton ID="lb" runat="server" CommandName="Pick" CommandArgument='<%# Eval("Code") %>' Text="pick" /></li></ItemTemplate><AlternatingItemTemplate><li class="alt"><%#: Eval("Name") %></li></AlternatingItemTemplate><SeparatorTemplate><!-- separator --></SeparatorTemplate><FooterTemplate></ul></FooterTemplate>"""),
        new("DataList", typeof(DataList), "asp:DataList", Inner: """<HeaderTemplate>Products</HeaderTemplate><ItemTemplate><%# Eval("Name") %> <asp:LinkButton ID="lb" runat="server" CommandName="Select" Text="select" /></ItemTemplate><SelectedItemTemplate><b><%# Eval("Name") %></b></SelectedItemTemplate><EditItemTemplate><asp:TextBox ID="et" runat="server" Text='<%# Bind("Name") %>' /></EditItemTemplate><FooterTemplate>end</FooterTemplate>""", Pairs: new[]
        {
            "RepeatColumns=2|RepeatDirection=Horizontal", "RepeatLayout=Flow|RepeatColumns=2", "SelectedIndex=1|DataKeyField=Code", "EditItemIndex=1",
            "RepeatLayout=UnorderedList|ShowHeader=False", "RepeatLayout=OrderedList|RepeatColumns=2", "ExtractTemplateRows=True|RepeatLayout=Table",
        }),
        new("ListView", typeof(ListView), "asp:ListView", Inner: """<LayoutTemplate><ul><asp:PlaceHolder ID="itemPlaceholder" runat="server" /></ul></LayoutTemplate><ItemTemplate><li><%# Eval("Name") %> <asp:LinkButton ID="lb" runat="server" CommandName="Select" Text="select" /></li></ItemTemplate><SelectedItemTemplate><li><b><%# Eval("Name") %></b></li></SelectedItemTemplate><EditItemTemplate><li><asp:TextBox ID="et" runat="server" Text='<%# Bind("Name") %>' /></li></EditItemTemplate><InsertItemTemplate><li><asp:TextBox ID="it" runat="server" Text='<%# Bind("Name") %>' /></li></InsertItemTemplate><EmptyDataTemplate>none</EmptyDataTemplate><ItemSeparatorTemplate><!-- separator --></ItemSeparatorTemplate>""", Pairs: new[]
        {
            "InsertItemPosition=FirstItem|DataKeyNames=Code", "EditIndex=1|DataKeyNames=Code", "SelectedIndex=1|DataKeyNames=Code", "InsertItemPosition=LastItem|EditIndex=0",
        }),
        new("FormView", typeof(FormView), "asp:FormView", Inner: """<ItemTemplate><%# Eval("Name") %> <%# Eval("Price", "{0:C}") %> <asp:LinkButton ID="lb" runat="server" CommandName="Edit" Text="edit" /></ItemTemplate><EditItemTemplate><asp:TextBox ID="et" runat="server" Text='<%# Bind("Name") %>' /></EditItemTemplate><InsertItemTemplate><asp:TextBox ID="it" runat="server" Text='<%# Bind("Name") %>' /></InsertItemTemplate><HeaderTemplate>head</HeaderTemplate><FooterTemplate>foot</FooterTemplate><EmptyDataTemplate>none</EmptyDataTemplate>""", Pairs: new[]
        {
            "AllowPaging=True|PageIndex=1", "DefaultMode=Edit|DataKeyNames=Code", "RenderOuterTable=False|AllowPaging=True", "DefaultMode=Insert|DataKeyNames=Code",
            "AllowPaging=True|PagerSettings-Mode=NextPreviousFirstLast",
        }),
        new("DetailsView", typeof(DetailsView), "asp:DetailsView", Pairs: new[]
        {
            "AllowPaging=True|PageIndex=1", "AutoGenerateEditButton=True|DefaultMode=Edit|DataKeyNames=Code", "AutoGenerateInsertButton=True|DefaultMode=Insert",
            "EnablePagingCallbacks=True|AllowPaging=True", "AutoGenerateDeleteButton=True|AutoGenerateEditButton=True|DataKeyNames=Code", "AllowPaging=True|PagerSettings-Mode=NumericFirstLast", "AutoGenerateEditButton=True|DataKeyNames=Code",
        }),
        new("Calendar", typeof(Calendar), "asp:Calendar", Base: "VisibleDate=2024-05-01|TodaysDate=2024-05-20", Pairs: new[]
        {
            "SelectionMode=DayWeekMonth|SelectedDate=2024-05-15", "ShowTitle=False|ShowNextPrevMonth=False", "FirstDayOfWeek=Monday|ShowGridLines=True",
            "Caption=Month|CaptionAlign=Bottom", "UseAccessibleHeader=False|DayNameFormat=Full", "SelectionMode=DayWeek|SelectedDate=2024-05-31",
            "NextPrevFormat=FullMonth|TitleFormat=Month", "VisibleDate=|TodaysDate=2024-05-20", "Enabled=False|SelectedDate=2024-05-15",
        }),
        new("Menu", typeof(Menu), "asp:Menu", Inner: """<Items><asp:MenuItem Text="Home" Value="home" NavigateUrl="~/default.aspx" /><asp:MenuItem Text="Products &amp; more" Value="products"><asp:MenuItem Text="Fruit" Value="fruit" /><asp:MenuItem Text="Tea" Value="tea" ToolTip="Green tea" /></asp:MenuItem><asp:MenuItem Text="Disabled" Value="off" Enabled="False" /><asp:MenuItem Text="Not selectable" Value="ns" Selectable="False" /></Items>""", Pairs: new[]
        {
            "Orientation=Horizontal|StaticDisplayLevels=2", "RenderingMode=Table|Orientation=Horizontal", "RenderingMode=List|IncludeStyleBlock=False",
            "MaximumDynamicDisplayLevels=0|StaticDisplayLevels=1", "RenderingMode=Table|StaticDisplayLevels=2", "StaticSubMenuIndent=20px|StaticDisplayLevels=2",
        }),
        new("TreeView", typeof(TreeView), "asp:TreeView", Inner: """<Nodes><asp:TreeNode Text="Home" Value="home" NavigateUrl="~/default.aspx" /><asp:TreeNode Text="Products &amp; more" Value="products" Expanded="True"><asp:TreeNode Text="Fruit" Value="fruit" /><asp:TreeNode Text="Tea" Value="tea" ToolTip="Green tea" ShowCheckBox="True" /></asp:TreeNode><asp:TreeNode Text="Closed" Value="closed" Expanded="False"><asp:TreeNode Text="Inside" Value="inside" /></asp:TreeNode></Nodes>""", Pairs: new[]
        {
            "ShowCheckBoxes=All|ShowLines=True", "ExpandDepth=0|EnableClientScript=False", "ShowExpandCollapse=False|NodeIndent=5", "ImageSet=XPFileExplorer|ShowLines=True",
            "ImageSet=Arrows|EnableClientScript=False", "PathSeparator=/|ShowCheckBoxes=Leaf",
        }),
        new("SiteMapPath", typeof(SiteMapPath), "asp:SiteMapPath", SiteMap: true, Pairs: new[]
        {
            "PathDirection=CurrentToRoot|PathSeparator= > ", "RenderCurrentNodeAsLink=True|ParentLevelsDisplayed=1", "ShowToolTips=False|PathSeparator=",
            "SkipLinkText=|RenderCurrentNodeAsLink=True",
        }),
        new("Login", typeof(Login), "asp:Login", Pairs: new[]
        {
            "RememberMeSet=True|DisplayRememberMe=False", "Orientation=Horizontal|TextLayout=TextOnTop", "RenderOuterTable=False|TitleText=", "InstructionText=Sign in|HelpPageText=Help|HelpPageUrl=~/help.aspx",
            "CreateUserText=Register|CreateUserUrl=~/new.aspx|PasswordRecoveryText=Forgot?|PasswordRecoveryUrl=~/forgot.aspx", "LoginButtonType=Link|LoginButtonText=Enter",
            "LoginButtonType=Image|LoginButtonImageUrl=~/img.png", "VisibleWhenLoggedIn=False|UserName=bob",
        }),
        new("ChangePassword", typeof(ChangePassword), "asp:ChangePassword", Pairs: new[]
        {
            "DisplayUserName=True|UserName=alice", "RenderOuterTable=False|ChangePasswordTitleText=", "ChangePasswordButtonType=Link|CancelButtonType=Link",
            "NewPasswordRegularExpression=.{8,}|NewPasswordRegularExpressionErrorMessage=Too short",
        }),
        new("CreateUserWizard", typeof(CreateUserWizard), "asp:CreateUserWizard", Pairs: new[]
        {
            "AutoGeneratePassword=True|RequireEmail=False", "DisplaySideBar=True|ActiveStepIndex=1", "LoginCreatedUser=False|DisableCreatedUser=True",
            "EmailRegularExpression=.+@.+|EmailRegularExpressionErrorMessage=Bad e-mail",
        }),
        new("PasswordRecovery", typeof(PasswordRecovery), "asp:PasswordRecovery", Pairs: new[] { "RenderOuterTable=False|UserNameTitleText=", "SubmitButtonType=Link|SubmitButtonText=Send" }),
        new("LoginStatus", typeof(LoginStatus), "asp:LoginStatus", Pairs: new[] { "LoginImageUrl=~/in.png|LogoutImageUrl=~/out.png", "LogoutAction=Redirect|LogoutPageUrl=~/bye.aspx" }),
        new("LoginName", typeof(LoginName), "asp:LoginName"),
        new("LoginView", typeof(LoginView), "asp:LoginView", Inner: """<AnonymousTemplate>anonymous <asp:Label ID="al" runat="server" Text="label" /></AnonymousTemplate><LoggedInTemplate>logged in</LoggedInTemplate>"""),
        new("UpdatePanel", typeof(UpdatePanel), "asp:UpdatePanel", Prefix: """<asp:ScriptManager ID="sm" runat="server" />""", Inner: """<ContentTemplate><asp:Label ID="ul" runat="server" Text="in the panel" /> <asp:Button ID="ub" runat="server" Text="Panel post" /></ContentTemplate>""", Pairs: new[]
        {
            "UpdateMode=Conditional|ChildrenAsTriggers=False", "RenderMode=Inline|UpdateMode=Conditional",
        }),
        new("ScriptManager", typeof(ScriptManager), "asp:ScriptManager", Pairs: new[] { "EnablePartialRendering=False|EnablePageMethods=True", "EnableCdn=True|EnableCdnFallback=True", "ScriptMode=Release|EnableScriptGlobalization=True" }),
        new("FileUpload", typeof(FileUpload), "asp:FileUpload", Pairs: new[] { "AllowMultiple=True|Enabled=False" }),
        // A grid's fields (each in a GridView of its own fields, with a bound field before it), a menu's and a tree's items, a list's items.
        new("BoundField", typeof(BoundField), "asp:BoundField", Base: "DataField=Name|HeaderText=Name", Host: Grid, Pairs: new[]
        {
            "DataField=Price|DataFormatString={0:C}", "DataField=Price|DataFormatString={0:N1}|HtmlEncodeFormatString=False", "DataField=Added|DataFormatString={0:d}",
            "HtmlEncode=False|DataField=Name", "NullDisplayText=(none)|DataField=Name", "DataField=Url|ConvertEmptyStringToNull=True|NullDisplayText=empty",
            "ReadOnly=True|DataField=Code", "SortExpression=Name|HeaderText=Sorted",
        }),
        new("CheckBoxField", typeof(CheckBoxField), "asp:CheckBoxField", Base: "DataField=Available|HeaderText=Available", Host: Grid, Pairs: new[] { "Text=yes|DataField=Available", "DataField=Name|ReadOnly=True" }),
        new("HyperLinkField", typeof(HyperLinkField), "asp:HyperLinkField", Base: "DataTextField=Name|DataNavigateUrlFields=Code|DataNavigateUrlFormatString=~/p.aspx?id={0}", Host: Grid, Pairs: new[]
        {
            "DataNavigateUrlFields=Code,Name|DataNavigateUrlFormatString=p.aspx?id={0}&n={1}", "DataTextFormatString=[{0}]|Target=_blank", "NavigateUrl=~/fixed.aspx|Text=fixed|DataNavigateUrlFields=",
            "DataNavigateUrlFields=Url|DataNavigateUrlFormatString=",
        }),
        new("ImageField", typeof(ImageField), "asp:ImageField", Base: "DataImageUrlField=Url", Host: Grid, Pairs: new[]
        {
            "DataImageUrlFormatString=~/img/{0}.png|DataImageUrlField=Code", "DataAlternateTextField=Name|DataAlternateTextFormatString=[{0}]", "NullImageUrl=~/none.png|NullDisplayText=none",
        }),
        new("ButtonField", typeof(ButtonField), "asp:ButtonField", Base: "Text=Pick|CommandName=Pick", Host: Grid, Pairs: new[]
        {
            "ButtonType=Button|CommandName=Select", "ButtonType=Image|ImageUrl=~/img.png", "DataTextField=Name|DataTextFormatString=[{0}]", "CausesValidation=True|ValidationGroup=g1",
        }),
        new("CommandField", typeof(CommandField), "asp:CommandField", Base: "ShowSelectButton=True", Host: Grid, Pairs: new[]
        {
            "ShowEditButton=True|ShowSelectButton=False", "ShowDeleteButton=True|ButtonType=Button", "ShowEditButton=True|ButtonType=Image|EditImageUrl=~/edit.png",
            "ShowCancelButton=False|ShowEditButton=True", "SelectText=Choose|ButtonType=Link",
        }),
        new("TemplateField", typeof(TemplateField), "asp:TemplateField", Base: "HeaderText=Template", Host: Grid, Inner: """<ItemTemplate><%# Eval("Name") %> <asp:LinkButton ID="lb" runat="server" CommandName="Pick" CommandArgument='<%# Eval("Code") %>' Text="pick" /></ItemTemplate><EditItemTemplate><asp:TextBox ID="et" runat="server" Text='<%# Bind("Name") %>' /></EditItemTemplate><HeaderTemplate>head &amp;</HeaderTemplate>"""),
        new("MenuItem", typeof(MenuItem), "asp:MenuItem", Base: "Text=Probe item|Value=probe", Host: """<asp:Menu ID="c" runat="server"><Items><asp:MenuItem Text="Home" Value="home" />{item}<asp:MenuItem Text="Last" Value="last"><asp:MenuItem Text="Child" Value="child" /></asp:MenuItem></Items></asp:Menu>"""),
        new("TreeNode", typeof(TreeNode), "asp:TreeNode", Base: "Text=Probe node|Value=probe", Host: """<asp:TreeView ID="c" runat="server"><Nodes><asp:TreeNode Text="Home" Value="home" />{item}<asp:TreeNode Text="Last" Value="last"><asp:TreeNode Text="Child" Value="child" /></asp:TreeNode></Nodes></asp:TreeView>"""),
        new("ListItem", typeof(ListItem), "asp:ListItem", Base: "Value=2|Text=Two", Host: """<asp:DropDownList ID="c" runat="server"><asp:ListItem Value="1">One</asp:ListItem>{item}<asp:ListItem Value="3">Three</asp:ListItem></asp:DropDownList>"""),
        new("ListItemInCheckBoxList", typeof(ListItem), "asp:ListItem", Base: "Value=2|Text=Two", Host: """<asp:CheckBoxList ID="c" runat="server"><asp:ListItem Value="1">One</asp:ListItem>{item}<asp:ListItem Value="3">Three</asp:ListItem></asp:CheckBoxList>"""),
        new("HtmlInputText", typeof(HtmlInputText), "input type=\"text\"", Base: "value=initial"),
        new("HtmlInputCheckBox", typeof(HtmlInputCheckBox), "input type=\"checkbox\""),
        new("HtmlSelect", typeof(HtmlSelect), "select", Inner: """<option value="1">One</option><option value="2" selected="selected">Two</option><option>Three</option>"""),
        new("HtmlTextArea", typeof(HtmlTextArea), "textarea", Inner: "text &amp; area"),
        new("HtmlAnchor", typeof(HtmlAnchor), "a", Base: "href=~/target.aspx", Inner: "anchor"),
        new("HtmlImage", typeof(HtmlImage), "img", Base: "src=~/img.png"),
        new("HtmlGenericControl", typeof(HtmlGenericControl), "div", Inner: "generic <b>div</b>"),
    };

    /// <summary>The properties not swept: the page's own (ID: the control is "c"), the data source (SweepPage binds), the theme's.</summary>
    static readonly HashSet<string> NotSwept = new(StringComparer.Ordinal)
    {
        "ID", "SkinID", "DataSourceID", "DataSource", "DataSourceObject", "Page", "Parent", "Site", "TemplateControl", "AppRelativeTemplateSourceDirectory",
        "BindingContainer", "NamingContainer", "UniqueID", "Controls", "Attributes", "Style", "ItemType", "SelectMethod", "UpdateMethod", "InsertMethod", "DeleteMethod",
    };

    public static IReadOnlyList<SweepCase> Cases(string control = null)
    {
        var cases = new List<SweepCase>();
        foreach (var sweep in Controls)
        {
            if (control != null && sweep.Name != control) continue;
            var index = 0;
            void Add(string name, string property, IReadOnlyList<(string Name, string Value)> settings, bool bind = false)
            {
                var page = sweep.Name + "/" + (index++).ToString("D4") + ".aspx";
                cases.Add(new SweepCase(sweep.Name, sweep.Name + "." + name, page, Page(sweep, settings, bind), sweep.SiteMap, property));
            }
            Add("(default)", null, Array.Empty<(string, string)>());
            foreach (var (property, value) in Settings(sweep))
                Add(property + "=" + Shown(value), property, new[] { (property, value) });
            foreach (var pair in sweep.Pairs ?? Array.Empty<string>())
            {
                var parts = pair.Split('|');
                var bind = parts[0] == "#bind";
                var settings = parts.Where(p => p != "#bind").Select(p => { var i = p.IndexOf('='); return (p[..i], p[(i + 1)..]); }).ToList();
                Add((bind ? "[bound]" : "") + string.Join("+", settings.Select(s => s.Item1 + "=" + Shown(s.Item2))), "(pair)", settings, bind);
            }
        }
        return cases;
    }

    static string Shown(string value) => value.Length > 40 ? "(long " + value.Length + ")" : value.Length == 0 ? "\"\"" : value;

    /// <summary>Every property setting of the control's sweep (sub-properties hyphenated, as the markup writes them).</summary>
    public static IEnumerable<(string Property, string Value)> Settings(SweepControl sweep)
    {
        // (for its styles' defaults; a control that reads the configuration when it is made, ScriptManager, has none outside a request)
        object instance = null;
        try { instance = Activator.CreateInstance(sweep.Type); } catch (Exception) { }
        foreach (var property in Swept(sweep.Type))
        {
            if (property.CanWrite && property.GetSetMethod() != null)
            {
                foreach (var value in SweepValues.Of(property, sweep.Html))
                    yield return (property.Name, value);
                continue;
            }
            // A sub-object (Font, a style, PagerSettings): its own properties.
            var type = property.PropertyType;
            if (type == typeof(FontInfo) || type == typeof(PagerSettings))
            {
                foreach (var sub in Swept(type).Where(p => p.CanWrite && p.GetSetMethod() != null))
                    foreach (var value in SweepValues.Of(sub, false))
                        yield return (property.Name + "-" + sub.Name, value);
            }
            else if (typeof(Style).IsAssignableFrom(type))
            {
                yield return (property.Name + "-BackColor", "Red");
                yield return (property.Name + "-CssClass", "probe");
                yield return (property.Name + "-Font-Bold", "True");
                object style = null;
                try { if (instance != null) style = property.GetValue(instance); } catch (Exception) { }
                foreach (var sub in Swept(type).Where(p => p.CanWrite && p.GetSetMethod() != null && !typeof(Style).GetProperties().Any(s => s.Name == p.Name)))
                    if (SweepValues.Typical(sub, style) is { } typical)
                        yield return (property.Name + "-" + sub.Name, typical);
            }
        }
    }

    /// <summary>The type's public properties the markup sets, by name.</summary>
    static IEnumerable<PropertyInfo> Swept(Type type)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).GroupBy(p => p.Name).Select(g => g.OrderBy(p => p.DeclaringType == type ? 0 : 1).First()).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (NotSwept.Contains(property.Name) || property.GetIndexParameters().Length > 0) continue;
            if (property.GetCustomAttribute<BrowsableAttribute>() is { Browsable: false }) continue;
            var visibility = property.GetCustomAttribute<DesignerSerializationVisibilityAttribute>()?.Visibility ?? DesignerSerializationVisibility.Visible;
            if (visibility == DesignerSerializationVisibility.Hidden) continue;
            var writable = property.CanWrite && property.GetSetMethod() != null;
            if (!writable && visibility != DesignerSerializationVisibility.Content) continue;
            if (writable && !SweepValues.Sweepable(property.PropertyType)) continue;
            yield return property;
        }
    }

    /// <summary>The markup of a case's page: the control's base attributes with the case's over them.</summary>
    static string Page(SweepControl sweep, IReadOnlyList<(string Name, string Value)> settings, bool bind)
    {
        var attributes = new List<(string Name, string Value)>();
        foreach (var part in sweep.Base.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = part.IndexOf('=');
            attributes.Add((part[..i], part[(i + 1)..]));
        }
        foreach (var (name, value) in settings)
        {
            attributes.RemoveAll(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            attributes.Add((name, value));
        }
        // (an item of a control, a field of a grid: the element alone, in its host's place for it)
        var tag = new StringBuilder("<").Append(sweep.Tag).Append(sweep.Host != null ? "" : sweep.Html ? " runat=\"server\" id=\"c\"" : " runat=\"server\" ID=\"c\"");
        foreach (var (name, value) in attributes)
            tag.Append(' ').Append(name).Append('=').Append(value.Contains('"') ? "'" + value + "'" : "\"" + value + "\"");
        var element = sweep.Tag.Split(' ')[0];
        var inner = bind ? "" : sweep.Inner;
        tag.Append(inner.Length == 0 && ((sweep.Html && element is "input" or "img") || sweep.Host != null) ? " />" : ">" + inner + "</" + element + ">");
        if (sweep.Host != null) tag = new StringBuilder(sweep.Host.Replace("{item}", tag.ToString()));
        return "<%@ Page Language=\"C#\" Inherits=\"SweepPage\" %>\r\n<!DOCTYPE html>\r\n<html>\r\n<head runat=\"server\"><title>sweep</title></head>\r\n<body>\r\n" +
            "<form id=\"form1\" runat=\"server\">\r\n<div><asp:Button ID=\"b\" runat=\"server\" Text=\"Submit\" /></div>\r\n" +
            (sweep.Prefix.Length > 0 ? sweep.Prefix + "\r\n" : "") +
            "<div id=\"probe\">\r\n" + tag + "\r\n</div>\r\n</form>\r\n</body>\r\n</html>\r\n";
    }
}
