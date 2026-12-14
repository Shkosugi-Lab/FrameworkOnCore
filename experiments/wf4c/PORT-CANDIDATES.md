# 移植版の候補

.NET Framework と .NET の両方にあるのに、動きや API が違うものの一覧です。移植版を作る(または移植版に足す)候補として管理します。

対象にするもの:

- 同じ名前のアセンブリやパッケージがあり、動きが違うもの。
  - 例: System.Data.SqlClient の `|DataDirectory|`。.NET Framework は展開し、.NET は例外にする。
- 同じ名前のアセンブリはあるが、.NET Framework にあったメンバーが .NET に無いもの。
  - 例: `SqlConnectionStringBuilder.AsynchronousProcessing`。使う所で MissingMethodException になる。
- .NET に無いが、.NET Framework のソースが公開されていて移植できるもの(referencesource、dotnet/maintenance-packages など。MIT)。

移植版は、変換器の部品ごとの選択で「移植版」と「.NET 版」から選べるようにします。既定は移植版です。

- 仕組み: `rules/packages.json` の `portOptions` と、`FrameworkOnCore.Analysis/catalog/components.json` の部品と選択肢。
- 詳しくは `README.md` の「System.Data.SqlClient の移植」。

## 移植済み

| 対象 | 違い(.NET 版) | 移植版 | 選択 |
|---|---|---|---|
| System.Data.SqlClient | 接続文字列の `\|DataDirectory\|` を拒否する。`Asynchronous Processing`・`Network Library`・`Connection Reset` を拒否し、`SqlConnectionStringBuilder` にそのプロパティが無い | FrameworkOnCore.Data.SqlClient(maintenance-packages 4.9.0)。.NET Framework 4.8 と同じく受け付ける(1.6.5-w2l.12 から。下の「済」) | `sql-client`(移植版 / .NET 版) |
| System.Drawing.Common | .NET 7 から Windows のみ(Linux は例外) | FrameworkOnCore.Drawing.Common(dotnet/runtime 6.0、libgdiplus) | `system-drawing`(移植版のみ) |
| System.Data.Linq | .NET に無い | FrameworkOnCore.Data.Linq(referencesource) | `linq-to-sql`(移植版 / 対応しない) |
| System.Web.DataVisualization | .NET に無い | FrameworkOnCore.Web.DataVisualization(referencesource) | `charts`(移植版 / 対応しない) |
| System.Web.Mobile | .NET に無い | FrameworkOnCore.Web.Mobile(referencesource) | `mobile-controls`(移植版 / 対応しない) |
| System.Data.Services.Client(WCF Data Services のクライアント。.NET Framework の 4.0 と、パッケージ Microsoft.Data.Services.Client 5.x) | .NET に無い。パッケージ 5.x の .NET 10 向け(netstandard1.1)はポータブル版で非同期だけ: `Execute`・`SaveChanges`・`Timeout` が無い(nop390 の Microsoft.WindowsAzure.Storage.dll が呼ぶ) | FrameworkOnCore.Data.Services.Client(OData .NET の maintenance-5.x、MIT。5.8.0 のソースに 5.8.3 の修正。.NET Framework 版と同じ ASTORIA_CLIENT の構成で、Microsoft.Data.Services.Client 5.8.5.0 の名前。System.Data.Services.Client 4.0.0.0 はその 39 型を移植版へ転送するアセンブリ(同じパッケージ)。ODataLib・EdmLib・System.Spatial はパッケージ 5.8.5 の netstandard1.1 がそのまま動くので移植しない(変換器が 5.8.5 に上げる)。比較: `tests/DataServicesClientParity`(.NET Framework 4.8 の WCF Data Services 5.8.5 のサービスに、5.8.5 と 4.0 のクライアントで 30 件を記録し、その応答を移植版に返す。5.8.5 とは観察も要求も一致、違いは HTTP の層のみ。4.0 とは 5.x の動きの違い: `known-differences.json`)(2026-11-28) | `wcf-data-services-client`(移植版 / 対応しない) |
| DbProviderFactories(System.Data.Common) | 構成ファイル(machine.config・web.config の `system.data/DbProviderFactories`)を読まず、.NET Framework が組み込みで持つプロバイダー(System.Data.SqlClient・OleDb・Odbc)も登録されていない。`GetFactory("System.Data.SqlClient")` が ArgumentException(SqlDataSource の `ProviderName="System.Data.SqlClient"`、アプリのコード) | 移植ではなく FrameworkOnCore.Web が登録する: 最初の要求の初期化で、.NET Framework の組み込みの 3 つと web.config の `add`・`remove`・`clear` を `DbProviderFactories.RegisterFactory` で(型の名前で。解決は使う時。2026-10-11)。SqlDataSource は要求の外でも組み込みの 3 つを登録する。Web アプリ以外(コンソール)は対象外 | なし(常に) |
| IIS の統合パイプライン(アプリが見るモード) | (ホストの問題) ASP.NET の統合パイプラインは IIS 本体(ネイティブ)が段階ごとに呼び出す作りで、移植版の下には IIS が無い: 移植版はクラシックの仕組みで処理し(統合にすると最初の要求で BuildIntegratedModuleCollection が失敗)、アプリには「クラシック」と見えていた (UsingIntegratedPipeline false、CurrentNotification・IsPostNotification・InsertEntityBody が PlatformNotSupportedException、system.web/httpModules だけのモジュールが動く。DNN のインストーラーは IIS の確認で止まり、mojoPortal はわかりやすい URL を別の方法で書き換えていた) | 処理はクラシックの仕組みのまま、アプリには元の IIS のモードを見せる(2026-11-30): UsingIntegratedPipeline、各段階の CurrentNotification・IsPostNotification(クラシックの各段階に IIS の段階名を付けた。IIS 10 で全段階を記録して一致)、InsertEntityBody(本文は読める状態のまま)、system.web/httpModules だけのアプリのモジュールは動かさない。元のプールがクラシックなら(capture-iis.ps1 が記録する managedPipelineMode、無ければ web.config が統合では 500.22 になる書き方)変換器が UseClassicMode を書く。IntegratedModeProbe(IIS 10 で記録)。HttpApplication.OnExecuteRequestStep(クラシックの各段階をコールバックで包む。呼ばれる段階の並びは IIS 10 と一致。レスポンスのフィルターは統合モードの AspNetFilterModule と同じ UpdateRequestCache)と WebSocket(AcceptWebSocketRequest: 要求が 101 で終わったら ASP.NET Core の WebSocket で受け入れ、.NET Framework の AspNetWebSocket をその上で動かす。system.webServer/webSocket の enabled、TransferRequest の子要求の扱いも IIS どおり)も使える(2026-12-04。IntegratedModeProbe を IIS 10 で記録し直して一致) | — |
| WCF のサーバー側(.svc、system.serviceModel、System.ServiceModel.Activation) | .NET はクライアントのみ | 移植ではなく CoreWCF で動かす: FrameworkOnCore.ServiceModel(System.ServiceModel.Activation の名前。AspNetCompatibilityRequirementsAttribute を持つ)。.svc と serviceActivations、web.config のエンドポイント・バインド・動作、WCF 4 の既定のエンドポイント、WSDL、ASP.NET AJAX の enableWebScript(w2l.15)。クライアントの型の FaultException は CoreWCF の障害として返す。ASP.NET 互換モード(aspNetCompatibilityEnabled: .svc の要求をアプリのパイプライン(モジュール、認証、セッション)に通し、WCF のハンドラー ServiceHttpHandlerFactory が CoreWCF に渡す。操作の中に HttpContext.Current)、AspNetCompatibilityRequirements の検証(IIS と同じ活性化エラー 500。既定は 4.5 以降 Allowed、httpRuntime targetFramework なしは NotAllowed)、アプリ独自の ServiceHostFactory(ServiceHost・ServiceHostFactory・WebServiceHostFactory を持つ。ホストのサービス動作、コードで足したエンドポイント、シングルトンのインスタンスを CoreWCF のホストに)、サービスの中の OperationContext.Current(.NET の WCF クライアントの型で、要求のヘッダー・プロパティ・メッセージ。RemoteEndpointMessageProperty も持つ)、netTcpBinding(CoreWCF.NetTcp、UseWebFormsNetTcp、ポート 808 か NetTcp:Port)。IIS 10 で記録: experiments/wf4c/wcf-oracle | `wcf-server`(CoreWCF / 対応しない) |
| double・float の文字列化と読み取り(System.Private.CoreLib) | .NET Core 3.0 から、書式なしは往復できる最短の桁(0.1 + 0.2 は `0.30000000000000004`。.NET Framework は 15 桁で `0.3`、float は 7 桁)、負のゼロと 0 に丸まる負の数は符号付き(`-0`、`-0.00`)、桁を決めた書式は 2 進の値そのものを偶数に丸める(2.675 の N2 は 2.67、22.5 の C0 は ¥22。.NET Framework は 15 桁から四捨五入で 2.68、¥23)。大きすぎる数の Parse は無限大(.NET Framework は OverflowException)。TimeSpan.From*(double) はミリ秒に丸めない | 移植ではなく置き換え: FrameworkOnCore.Compat の FrameworkNumbers・FrameworkParsing(.NET Framework の number.cpp の FormatDouble と同じく、15 桁〈float は 7 桁、R・G16 以上・E15 以上は 17 桁〉を正確な値から四捨五入で取り、その桁の decimal〈範囲外は整数〉を書式化)。変換器が、アプリの文字列化(ToString、連結、補間、string.Format の引数、Convert.ToString、Append・Write、VB の & と CStr)を書き換える(FOC1008。式ツリーの中は除く)。FrameworkOnCore の System.Web も同じ実装(System.Web.Util.FrameworkNumbers)で、バインドした値(Eval、BoundField などの書式、リストの項目、`<%= %>`、JavaScriptSerializer)を書き、サーバーがコンパイルするコード(ページの式、App_Code、CodeFile)を同じ解析で書き換える(w2l.18。2026-10-19。platformReplacements もサイトの bin の frameworkoncore.platform.txt で同じく)。.NET Framework 4.8 との比較 2,647,080 件(値・書式 58・カルチャ 9、double と float)で一致 | `floating-point`(.NET Framework と同じ / .NET のまま) |
| Visual Basic のランタイム(Microsoft.VisualBasic) | StrConv は Windows 以外で PlatformNotSupportedException(LCMapString)。Asc は カルチャの ANSI コードページ(.NET Framework はシステムの: Shift_JIS の Asc("あ") は -32096、.NET の en-US では 63)。Str・Format・FormatNumber・FormatCurrency・FormatPercent の double は .NET の桁と丸め。CDbl の大きすぎる数は無限大 | 移植ではなく置き換え: FrameworkOnCore.Compat の VisualBasicText(platformReplacements、FOC1008 の vbparse)。StrConv は Windows ではランタイムのもの、ほかでは Windows と同じ変換(ロケールの ANSI コードページで往復。Windows の StrConv と比べるテスト)(2026-10-19) | `floating-point`(数値の分)、`encoding-default`(Asc) |
| System.Configuration(System.Configuration.ConfigurationManager の移植) | — | FrameworkOnCore.Configuration(referencesource)。.NET Framework では System.dll にあったクラス(AppSettingsReader、ApplicationSettingsBase、LocalFileSettingsProvider、System.Net の構成)のメッセージ 37 件がリソースに無く、例外が ArgumentNullException(format)になっていた。内部のファクトリが無いアセンブリ名(WebFormsForCore.Configuration)で型を探していて `Properties.Settings.Default` が動かなかった。接続文字列の `\|DataDirectory\|` を読むときに展開していた(.NET Framework は値のまま。machine.config の LocalSqlServer が `C:\...\App_Data\aspnetdb.mdf` に見えた): 自分で展開するプロバイダー(System.Data.SqlClient〈FrameworkOnCore の移植版〉・OleDb・名前の無いもの)には値のまま返す。ConfigProbe で見つけた(2026-10-19) | なし(常に) |
| .NET Framework の言語パック(System.Web の文言の日本語など) | .NET に言語パックは無い。言語パックのあるサーバー(日本語の Windows では普通 ja)で UI カルチャがその言語のとき、Calendar の「カレンダー」、Login・Wizard・GridView のコマンドの文字、エラーページなどがその言語になる。FrameworkOnCore は英語だけだった | 移植ではなく独自の翻訳: リポジトリの `translations/<言語>/<アセンブリ>/<リソース>.<言語>.resx`(英語の原文から訳したもの。MIT。GitHub で管理し、`translations/check.ps1` と単体テストで検査)を各パッケージのサテライトにする。日本語は System.Web の全 3,369 件と、ほかの 12 アセンブリの全 4,061 件(2026-10-20)(画面のレイアウトが崩れないよう、.NET Framework の日本語の文言より表示幅が広くならない。check.ps1 が幅だけを比べる)。使う言語は Studio の「アプリの設定」の「言語パック」(設定 `languages`。英語と 23 言語から選ぶ。既定は英語と元のサーバーに言語パックがあった言語〈capture-culture.ps1 の LanguagePacks〉)。文言は Microsoft の訳と同じとは限らない(Calendar の「前の月を表示」と「先月へ移動」)。Microsoft の言語パックは使用許諾(.NET Framework と言語パックの Supplemental License Terms 1.c)が Windows 以外で動かすための配布を禁じるので、Linux に配置しないとき(`--deploy none`)に選んだ場合だけ使う(2026-10-19) | `language-packs`(FrameworkOnCore の翻訳 / Microsoft の言語パック〈Windows のみ〉)、設定 `languages` |
| CultureInfo.DisplayName・Parent・EnglishName・NativeName | DisplayName は Windows の表示言語の名前(.NET Framework は mscorlib の名前を UI カルチャの言語で: 言語パックが無ければ英語の「Chinese (Simplified, PRC)」。最初に作った要求の UI カルチャのまま)。zh-CN・zh-TW の親が zh-Hans・zh-Hant(.NET Framework は zh-CHS・zh-CHT)。Linux の EnglishName・NativeName は ICU の名前(「Chinese (Taiwan)」「中文（台灣）」) | 置き換え: FrameworkOnCore.Compat の FrameworkCultures(platformReplacements。インスタンスのプロパティの読み取りも書き換える)。DisplayName は、訳のある言語(言語パックがあった言語)の UI カルチャなら .NET の名前、それ以外は元のサーバーの Windows の英語名(カルチャ プロファイルの EnglishName。Microsoft の言語パックを選んだ Windows 配置だけは mscorlib の名前の表)。mscorlib 独自の英語名(「Chinese (Simplified, PRC)」「Hong Kong S.A.R.」)は再現しない。EnglishName・NativeName は元のサーバーのカルチャ プロファイル。FrameworkOnCore の System.Web の Page.Culture・UICulture も同じ。App_GlobalResources・App_LocalResources は .NET Framework の親の並びで探す(Strings.zh-CHS.resx が zh-CN で見つかる)(2026-10-19) | `language-packs`(DisplayName)、ほかは常に |
| System.Web が作るカルチャのデータ(Linux) | ICU のデータに元のサーバーのカルチャ プロファイルを入れても表せないもの: th-TH の週の始まり(月曜)、ar-SA の 2 桁の年(dd/MM/yy)と日付の区切り、es-419 の通貨記号 XDR、fa-IR の通貨の桁、ネイティブの数字、GetAllDateTimePatterns の 2 番目以降、Calendar.TwoDigitYearMax(th-TH は Windows 2592、ICU 2572。2 桁の年の解釈が変わる) | FrameworkOnCore の System.Web が、web.config の globalization・ページの Culture・UICulture・auto・InitializeCulture で作るカルチャに App_Data\culture-profile.json の値を入れる(CultureOverlay。読み取り専用にする前)。capture-culture.ps1 は TwoDigitYearMax、名前、指定された中立カルチャ(zh-Hans)も記録する。アプリが `new CultureInfo(...)` で作るものは ICU のデータのまま(2026-10-19) | なし(プロファイルがあれば常に) |
| ファイルの一覧(Directory.GetFiles など) | Linux はフォルダーの持つ順(NTFS は名前順)、パターンは大文字小文字を区別する(`*.txt` が readme.TXT を返さない)。8.3 名で合っていたもの(`*.xls` の book.xlsx、`*.htm` の page.html、`*.` の .hidden)を返さない(Windows でも)。Path.GetInvalidPathChars は 33(.NET Framework 36。Linux 1)、GetInvalidFileNameChars は Linux で 2 | 置き換え: FrameworkOnCore.Compat の FrameworkFiles(Directory・DirectoryInfo の GetFiles・EnumerateFiles・GetDirectories・GetFileSystemEntries など、Path の 2 つ。AppContext の FrameworkOnCore.ShortNamePatterns=false で 8.3 名の分を止める)。FrameworkOnCore 自身の一覧(テーマの CSS・スキン、App_Browsers、App_Code、bin の DLL、バンドルの IncludeDirectory)も名前順で、`*.dll`・`*.browser` は大文字小文字を区別しない。DataFileProbe で見つけた(2026-10-19) | なし(常に) |
| MVC 5・Web Pages・Razor 3(Microsoft.AspNet.Mvc・.WebPages・.Razor) | .NET に無い。Microsoft の .NET Framework 向け DLL は .NET 10 でも動くが、その許諾(.NET Library EULA)は逆アセンブルを禁じ、変換器の DLL の書き換えに当たる。.NET の数値の動き(0.30000000000000004、N2 の偶数丸め、"1e400" を ∞ で受け付ける) | FrameworkOnCore.Web.Mvc・.Web.WebPages・.Web.WebPages.Razor・.Web.WebPages.Deployment・.Web.Helpers・.Web.Razor(AspNetWebStack v3.3.0、Apache 2.0。2026-10-22) | なし(常に移植版) |
| Web API 2(Microsoft.AspNet.WebApi・.WebApi.Core・.WebHost・.Client・.Owin・.Cors) | 同上(許諾、.NET の数値の動き、yaf の static readonly への書き込みが FieldAccessException) | FrameworkOnCore.Net.Http.Formatting・.Web.Http・.Web.Http.WebHost・.Web.Http.Owin・.Web.Cors・.Web.Http.Cors(AspNetWebStack v3.3.0。2026-10-22) | なし(常に移植版) |
| .NET の DataAnnotations の文言(System.ComponentModel.Annotations) | .NET Framework は言語パックで日本語(「EnrollmentDate フィールドが必要です。」)、.NET は英語(「The EnrollmentDate field is required.」)。MVC の検証の `data-val-required` に出る(mvcmovie、contoso)。.NET は自分のアセンブリのサテライトをそのアセンブリの隣(共有フレームワークのフォルダー)でしか探さない | 独自の翻訳(62 件。translations\ja\System.ComponentModel.Annotations)のサテライトを FrameworkOnCore.Web のパッケージに入れ(bin\ja)、System.Web の FrameworkSatellites が見つからなかったサテライトを bin\&lt;カルチャ&gt; で探す(2026-10-22)。文言は FrameworkOnCore の訳(「EnrollmentDate は必須です。」)で、元のサーバーと同じではない | 部品 language-packs の言語(他の翻訳と同じ) |
| UTF-7(`Encoding.GetEncoding("utf-7")`) | .NET 5 から NotSupportedException(SYSLIB0001。XSS の危険のため) | 変換器: ソースが UTF-7 を名指しするときだけ `System.Text.Encoding.EnableUnsafeUTF7Encoding` を入れる(2026-10-19) | なし |
| Encoding.Default と ANSI コードページ(System.Web の `<globalization fileEncoding>` の既定、コンパイラーのソースの読み方) | .NET の Encoding.Default は UTF-8(.NET Framework はシステムの ANSI コードページ: 日本語の Windows では Shift_JIS)。System.Web は fileEncoding の無いページ・App_Code・CodeFile を Encoding.Default で読むので、BOM の無い Shift_JIS のページは U+FFFD になり、App_Code はコンパイルできない(CS1001)。web.config の `encoding="shift_jis"` は CodePagesEncodingProvider を登録するまで読めない(XmlException。UseWebForms が登録していたが、それより前に読む所では読めない)。コンパイラー(Roslyn)は BOM の無い UTF-8 でないファイルを Windows では ANSI コードページで読むが、Linux には無い(CS1056) | FrameworkOnCore.Web の AnsiCodePage: 実行時オプション `FrameworkOnCore.AnsiCodePage`(変換器が書く)、無ければ Windows の GetACP、無ければ LANG のカルチャ。fileEncoding の無いファイルは BOM、UTF-8 として正しければ UTF-8、それ以外は ANSI コードページ(.NET Framework は BOM が無ければ ANSI だけ。UTF-8 の判定は .NET Framework では文字化けしていたページを正しく読む違い)。System.Web の読み込み時にコードページを登録する。変換器: BOM の無い UTF-8 でないソースのあるプロジェクトに `CodePage`(BOM の無い UTF-8 のファイルのほうが多いプロジェクトでは、代わりにそのファイルを UTF-8〈BOM 付き〉にする)、サーバーが読むページがそうならオプション。書き換えるソースは元の文字コードと BOM のまま、書き換えない行はバイトのまま(1.6.5-w2l.25。2026-10-30) | `encoding-default`(アプリの Encoding.Default の分)、ほかは常に |
| XmlConvert.ToString(double・float) | R が最短の桁(0.7000000000000001。.NET Framework は 15 桁で往復しなければ 17 桁の 0.70000000000000007) | 置き換え: FrameworkNumbers.XmlText(platformReplacements。アプリのコードの分。DataSet・XmlSerializer の中は下の「対応できないもの」)(2026-10-19) | `floating-point` |
| BinaryFormatter(WebFormsForCore.Serialization.Formatters: セッション状態、ViewState の [Serializable] のオブジェクト、プロファイル、ResX) | .NET では CultureInfo・Type(RuntimeType)・NameValueCollection・TextInfo・CaseInsensitiveComparer などが [Serializable] でない(SerializationException、NameValueCollection は PlatformNotSupportedException)。.NET Framework が書いたセッションの CultureInfo・NameValueCollection・Type を読めず、書けなかった。型の名前を .NET のアセンブリ名(System.Private.CoreLib、System.Web 10.0.29.0)で書いた | FrameworkSurrogates: .NET Framework と同じ型名・メンバーで書き、.NET Framework が書いたものを読む(CultureInfo は名前と UseUserOverride から作り直す)。型の名前は .NET Framework の名前(mscorlib・System などの facade の転送元、ポートの System.Web は 4.0.0.0)。往復テスト(tests/RuntimeUnitTests/RoundTrip)で見つけた(2026-10-30) | なし(常に) |
| System.Resources.ResourceWriter・ResourceReader(App_GlobalResources・App_LocalResources の .resources) | 文字列とプリミティブ以外(Color、Bitmap、アプリの [Serializable] の型)を書けない(PlatformNotSupportedException)・読めない(NotSupportedException)。そういう .resx のあるフォルダーのコンパイルが失敗した | System.Web の SerializedResources: .NET Framework と同じ形式(型の名前と BinaryFormatter のバイト)で書き(AddResourceData)、プロバイダーと型付きクラスの ResourceManager に SerializedResourceSet を渡してポートの BinaryFormatter で読む(2026-10-30) | なし(常に) |
| BinaryWriter の既定のエンコーディング | .NET は Encoding.UTF8(孤立サロゲートを U+FFFD に置き換える)、.NET Framework は例外を投げる UTF-8(EncoderFallbackException)。ViewState・セッション状態に孤立サロゲートを含む文字列があると .NET Framework は書けず、ポートは黙って値を変えていた | System.Web の ObjectStateFormatter と SessionStateUtility の BinaryWriter に例外を投げる UTF-8 を渡す(2026-10-30) | なし(常に) |
| DeflateStream(などの Stream)の Read | .NET 6 から要求より少なく返すことがある。SessionStateItemCollection.Deserialize が一度の Read で足りると仮定し、`<sessionState compressionEnabled="true">` の SQL Server・StateServer のセッションで大きい項目が「セッション状態の情報が無効」になった | ReadAtLeast で全部読む(2026-10-30) | なし(常に) |
| CultureInfoConverter・VersionConverter(TypeConverter: ViewState、ResX、プロファイルの serializeAs="String") | CultureInfoConverter は GetCultures のインスタンス(変換器が持ち回る。ユーザーの上書き無し)を返す、.NET Framework は `new CultureInfo(name)`。VersionConverter は .NET 7 から(.NET Framework に無く、Version は BinaryFormatter で書かれた。ポートの文字列を .NET Framework が読めない) | System.Web の FrameworkConverters と SettingsPropertyValue: CultureInfo は新しいインスタンス、Version には変換器を使わない(2026-10-30) | なし(常に) |
| スレッドの中止(Response.End・Redirect・Server.Transfer の ThreadAbortException) | .NET にスレッドの中止は無い(Thread.Abort・ResetAbort は PlatformNotSupportedException)。.NET Framework は Response.End で投げた ThreadAbortException を、それを捕まえた catch の終わりでもう一度投げた(ResetAbort しない限り): catch (ThreadAbortException)・catch (Exception)・型の無い catch のあとのコードは動かず、ページは先に進まなかった。FrameworkOnCore の Response.End は ThreadAbortException を一度だけ投げるので、捕まえた catch のあとのコードが動き(セッションへの書き込み、もう一度の Redirect)、ページの残りの段階(Render)も動いた。その例外の Message は「System error.」(.NET Framework は「Thread was being aborted.」: ページ メソッドの JSON のエラー) | 移植ではなく書き換えとポート: 変換器が、try の中で Response.End・Redirect(endResponse が定数 false でないもの)・RedirectPermanent・Server.Transfer を呼び、ThreadAbortException を捕まえうる catch の中身を try / finally にし、finally で System.Web.Util.ResponseEnd.RaiseAgain() を呼ぶ(FOC1009。C# と VB、終了が保留のときだけ投げ直す)。サーバーがコンパイルするコード(ページのスクリプト、App_Code)も System.Web が同じ解析で書き換える。Page は段階ごとに保留の終了を見て止まる。Message は .NET Framework のもの。try が呼ぶメソッドの中の終了は見つけない。NavigationProbe で見つけた(1.6.5-w2l.25。2026-10-31) | なし(常に) |
| カルチャの名前(`new CultureInfo(name)`・`CultureInfo.GetCultureInfo`・`CreateSpecificCulture`) | .NET(ICU。Linux、NLS でない Windows)はほとんどどんな名前でもカルチャを作る。.NET Framework 4.8(Windows 10 以降)は、Windows の名前の文法に合わない名前を CultureNotFoundException にする(Auto・abcd・root・en-ZZZ・en-1234・zh-yue。xx-YY・en-ZZ・en-Latn-US のように文法に合う未知の名前は「Unknown Locale」で作る: このマシンの Windows PowerShell 5.1 で測った)。be の管理画面は言語の設定 "Auto" の `new CultureInfo("Auto")` が投げて catch でサーバーの言語にする作りで、Linux では英語の画面になった | 移植ではなく置き換え: 変換器が 3 つの呼び出しを FrameworkOnCore.Compat の FrameworkCultures.Create・GetCultureInfo・CreateSpecificCulture に書き換える(platformReplacements)。測った文法(WindowsLocaleName)に合わない名前は投げる(.NET Framework の 914 の名前のうち文法に合わない zh-CHS・zh-CHT は通す)。NLS(UseNls)なら書いたまま。FrameworkOnCore の System.Web が作るカルチャ(Accept-Language の auto、`<globalization>`、Page.Culture)も同じ(System.Web.Util.FrameworkCultures.ThrowIfRefused: Accept-Language「abcd, ja」は .NET Framework と同じく ja)。テスト: CompatTests、RuntimeUnitTests の CultureNamesTests(1.6.5-w2l.27。2026-11-02) | なし(常に) |
| `new Uri(string)` のルートからのパス | Unix の .NET は `/trackback.axd` を絶対の file URI(`file:///trackback.axd`)にする。Windows(.NET Framework も .NET も)は UriFormatException。be のトラックバックは url が無いと `Request.Params["url"]`(サーバー変数 URL)を Uri にし、Linux ではそのファイルを読みに行った | 置き換え: 変換器が `new Uri(string)` を FrameworkOnCore.Compat の WindowsUri.Create(string) に書き換える(UriKind つき・TryCreate・IsWellFormedUriString は以前から)。テスト: CompatTests(1.6.5-w2l.27。2026-11-02) | なし(常に) |
| `HttpResponseMessage.Content`(Web API 2) | .NET 5 から、内容を設定しない応答の Content は null でなく空の EmptyContent。Web API 2(.NET Framework 向けに書かれた)は `Content == null` で「本文なし」を判断していたので、本文なしの応答(204、`Request.CreateResponse(status)`)に Content-Type・Content-Length: 0 などが付き、トレースやエラーの処理も変わった。また Web API 5.2 の `Request.CreateResponse(status)`・`CreateResponse()` は Content を設定しない(.NET の空の内容を StreamContent に置き換えない) | ポート: FrameworkOnCore の Web API(WebHost・Owin・Web.Http)が ResponseContent.IsNone(null か EmptyContent)で判断する(HttpControllerHandler、WebHostExceptionHandler、HttpMessageHandlerAdapter、RequestMessageHandlerTracer)。Net.Http.Formatting の CreateResponse は Content を設定しない。be の Web API(管理画面)で見つけた。テスト: RuntimeUnitTests の WebApiResponseTests(1.6.5-w2l.27。2026-11-02) | なし(常に) |
| System.Web.Extensions の debug 用スクリプト(MicrosoftAjax.debug.js など 13 本) | `compilation debug="true"` で .NET Framework は debug 用(Sys.Debug.isDebug が true: 引数の検査、Sys.Debug.trace、非同期ポストバックの開始スクリプトの要素を head に残す)を返す。FrameworkOnCore の .debug.js はリリース用の写しだった | ポート: スクリプトのソース(referencesource の .jsa と .js。MIT。#if DEBUG、##DEBUG、ドキュメント コメント)から Microsoft のビルドと同じ手順で作った(RuntimeUnitTests の AjaxDebugScript: プリプロセッサ、コメントの除去、ドキュメントからの引数の検査、関数の命名とプロトタイプの関数の取り出し)。13 本とも .NET Framework 4.8 の System.Web.Extensions.dll のリソースとバイト単位で同じ(AjaxDebugScriptTests。2026-11-28)。Ajax Control Toolkit の写しはライセンスの記載が無いため使わない | なし(常に) |

## 候補

優先度の目安:
- 高: 見つかったアプリがあり、普通に使われる。
- 中: 見つかったアプリがある。
- 低: まだ見つかっていない、または使う所が限られる。

### System.Data.SqlClient(移植版に足す)

.NET Framework 4.8 の System.Data.dll と移植版の公開 API を比べた結果です(2026-10-02)。SqlTypes は .NET の System.Data.Common にあるので除いています。

| 違い | .NET Framework | 移植版・.NET 版 | 見つかった所 | 優先度 |
|---|---|---|---|---|
| **済(w2l.12)** 接続文字列のキーワード `Asynchronous Processing`(`async`)、`Connection Reset`、`Network Library`(`net`、`network`) | 受け付ける(`Asynchronous Processing` と `Connection Reset` は 4.5 から無視、`Network Library=dbmssocn` は TCP) | .NET 版は例外(Keyword not supported など)。古いアプリの接続文字列によくある。移植版は .NET Framework と同じく受け付ける。`Context Connection=true`(SQL CLR の中の接続)は、無いので例外のまま | n2 の接続文字列の例(docs/example.web.config の SQL Server 2000 用: `Network Library=DBMSSOCN`)。コーパスの設定ファイルには無い | 高 |
| **済(w2l.12)** `SqlConnectionStringBuilder` の `AsynchronousProcessing`、`ConnectionReset`、`NetworkLibrary`、`ContextConnection` | ある | .NET 版には無い(MissingMethodException)。移植版にはある | wt の Elmah.dll(`AsynchronousProcessing`)。変換レポートから消えた | 高 |
| **一部済(w2l.13)** `SqlConnectionStringBuilder.TransparentNetworkIPResolution` と接続文字列のキーワード(.NET Framework 4.6.1 から) | ある。最初の IP を短い待ち時間(500 ミリ秒以上)で試し、だめなら並列に試す | 移植版は受け付ける。接続の仕方は .NET 版と同じ(順に試す。並列は MultiSubnetFailover のとき)。同じ試し方には SNI の変更が要る | — | 低 |
| **済(w2l.13)** `SqlParameterCollection.Add(string, object)` | ある(廃止予定) | .NET 版には無い。移植版にはある | — | 中 |
| **済(w2l.13)** `SqlDataSourceEnumerator`、`SqlClientFactory.CreateDataSourceEnumerator` | ある(サーバーの一覧。ネイティブの SNI に問い合わせる) | .NET 版には無い。移植版は SQL Server Browser にブロードキャストで問い合わせる(SSRP、UDP 1434。ネイティブの SNI と同じ問い合わせ)。表(列、行)は .NET Framework と同じ。この PC では、.NET Framework の方は 36 秒かけて 0 件、移植版は 2 秒で SQLEXPRESS を返した | — | 低 |
| Always Encrypted(`SqlColumnEncryption*`、`ColumnEncryptionSetting` など)、Azure AD 認証(`SqlAuthenticationProvider`、`Authentication`) | ある | 無い(Microsoft.Data.SqlClient にはある) | — | 低 |
| `SqlConnection.EnlistDistributedTransaction`(COM+)、`SqlCommand.NotificationAutoEnlist` | ある | 無い | — | 低 |

### ほかのアセンブリ

| 対象 | 違い | 見つかった所 | ソース | 優先度 |
|---|---|---|---|---|
| WCF Data Services の残り: サービス側(System.Data.Services・Microsoft.Data.Services の DataService)。クライアントの 4.0 だけの動き(4.0 のアプリも移植版では 5.x の動き: `$filter` の括弧が無い、Atom を ODataLib が書く、変更の応答の Headers に Content-ID が無い、ResolveName を複合型には呼ばない。サービスは同じに受け付ける)。DataServiceCollection の TrackingMode.None で AddObject・DeleteObject したあとの SaveChanges が NullReferenceException(5.8.5 自身も。4.0 は保存する)。メディア リソース(SetSaveStream・GetReadStream)と JSON の詳細はケースが無い | クライアントは移植済み(上の「移植済み」)。サービスは .NET に無い | 4.0 の動き: be(ギャラリー)、mojo(BingSearchContainer)、be の NuGet.Core.dll。サービス: コーパスでは未確認 | サービス: OData .NET の maintenance-5.x(`WCFDataService/Service`、MIT)。4.0 のクライアントのソースは公開されていない | 低 |
| WCF のサーバー側の残り: 独自のファクトリーが `ServiceHostFactoryBase.CreateServiceHost(string, Uri[])` や `ServiceHost.CreateDescription`・`InitializeDescription` を上書きしているとコンパイルできない(移植版のホストは CoreWCF のもので、これらの型は CoreWCF の型。よく使う `CreateServiceHost(Type, Uri[])` と System.ServiceModel の Binding を渡す `AddServiceEndpoint` は .NET Framework と同じ型で書ける)、互換モード以外(side by side)で .svc の要求にアプリのモジュール(BeginRequest・AuthenticateRequest・EndRequest)が走らない(IIS では PostAuthenticateRequest まで走る)、ファクトリーがアプリの起動時に走る(IIS は最初の要求で、互換モードではその HttpContext.Current がある)、OperationContext.Current の Channel・Host・EndpointDispatcher・InstanceContext・ServiceSecurityContext・IncomingMessageProperties の Encoder(クライアントの型が CoreWCF のものと違う)、CoreWCF の ServiceEndpoint は Behaviors ではなく EndpointBehaviors、WebHttpBehavior に引数なしのコンストラクターが無い | .NET はクライアントのみ。上の「移植済み」の WCF のサーバー側で大半は動く | mojo の Microsoft.ApplicationServer.Caching.Core.dll、Microsoft.WindowsFabric.Common.dll(`BindingElement.BuildChannelListener` など、チャネルの実装) | CoreWCF | 低 |

## 移植では対応できないもの(参考)

コーパスとテストの既知の差を「対応しない」と「ポートで合わせられる」に分けた表、残した項目の大きさ: [KNOWN-DIFFERENCES.md](KNOWN-DIFFERENCES.md)(2026-12-11)。

サードパーティ製の部品(ELMAH、log4net、EPPlus、iTextSharp、SQLite、Oracle、MySQL、Npgsql、ReportViewer)を変換して動かした結果: [THIRD-PARTY.md](THIRD-PARTY.md)(2026-12-15。ReportViewer は .NET にない AppDomain の機能で止まる)。

.NET のランタイムそのもの(System.Private.CoreLib)の違いは、アセンブリを差し替えられないので移植の対象になりません。変換器の書き換え(`platformReplacements`、`dllCallReplacements`)か、既知の差として扱います。

アプリのコードがこれらの違いに頼っている所は、src/FrameworkOnCore.BehaviorAnalyzers(FOC1101-1107)が見つけ、解析(API-ANALYSIS.md、Studio の「自分で対応する所」)と変換レポート(「.NET では結果が変わる書き方」)に出す(2026-11-28):
例外のメッセージを決まった文と比べる所(FOC1101)、文字列の GetHashCode の値を使う所(FOC1102)、文字列がキーの Hashtable を順に回して出す所(FOC1103)、
ICU と NLS で無視される文字が違う文字列の検索・比較(FOC1104。.NET 10 の ICU と NLS で測った表: ICU は制御文字・U+200B を、NLS は表に無い新しい文字(₽ U+20BD など)を無視する。U+00AD・U+200D・U+FEFF はどちらも無視)、
SecurityProtocol に SSL 3.0 を入れる所(FOC1105。.NET は NotSupportedException)、ServerCertificateValidationCallback を HttpClient・WCF のクライアントと使う所(FOC1106。.NET の HttpClient は ServicePointManager を見ない)、
DataTable の式の Convert(..., 'System.String')(FOC1107)。カタログの部品 exception-messages(Exception.Message 自体も)、text-elements(StringInfo)も「動きが違う」。

- AppDomain の作成、Remoting、Code Access Security(Evidence など)
  - 見つかった所: be・dnn・mojo・n2・nop390 の System.Web.WebPages.Deployment.dll、NuGet.Core.dll、imis の ReportViewer、n2 の log4net.dll。
- `LambdaExpression.CompileToMethod`(be の SimpleInjector.dll)、`Debug.Listeners`、`ServicePointManager.CertificatePolicy`(mojo の Mono.Security.dll)。
- (対応済み: 上の「移植済み」の double・float の文字列化。wt の ¥23 と ¥22 は一致するようになった。2026-10-19)
- デザイナー(System.Design、`ControlDesigner` など)。Visual Studio のデザイン時だけのもの。
- 文字列のハッシュ値のランダム化。.NET はプロセスごとに `string.GetHashCode` を変える(.NET Framework は変えない)ため、Hashtable の列挙順が違う。
  StateBag(項目が多いと Hashtable)が保存する ViewState の項目の並び、WebPartManager.AvailableTransformers の並び。Cache の 1 回の削除で呼ばれるコールバック(項目自身のものと、依存する項目のもの)の順番も、委譲のハッシュ値の作り方が違うので入れ替わる(IIS は依存する項目が先。どれが・いつ・なぜ消えたかは同じ。2026-11-28)。(対応済み: Linux でフォルダーへの CacheDependency が、フォルダーにファイルを足しても切れなかった。LifetimeTests の "cache: dependencies"。Windows で切れる経路は、フォルダーを親フォルダーの項目として監視しようとすると例外になり〈FindFirstFile がフォルダーを見つけ、属性がフォルダー〉、フォルダー自体の監視〈中のすべての変更〉に切り替わるもの。移植の Linux 用の FindFileData.FindFile が File.Exists だけを見てフォルダーを「無い」と答え、まだ無いファイルとして親フォルダーの項目で監視されていた。フォルダーも見つけるようにした〈web.config の codeSubDirectories も同じ関数でフォルダーを探しており、Linux では NullReferenceException だった〉。2026-12-04)中身は同じ(コントロールの比較で見つけた。2026-10-11)。
- `ServicePointManager.SecurityProtocol` の既定。.NET Framework は `<httpRuntime targetFramework>` が 4.6 より前(wt の 4.5.2)だと SSL 3.0 / TLS 1.0 で、
  TLS 1.2 だけのサーバー(PayPal)に繋がらない。.NET はシステムの既定(TLS 1.2/1.3)。古い既定に合わせることはしない(既知の差。2026-10-31、wt の PayPal。
  2026-11-03 の nop の PayPal IPN・PDT のハンドラーも同じ: 元は 500、変換後は PayPal が答える)。
- 例外メッセージの言語。.NET Framework は言語パックで日本語(「Int16 型の値が大きすぎるか…」)、.NET のランタイムは英語のみ(既知の差。System.Web の文言は FrameworkOnCore の訳)。
- Response.End(Thread.Abort が無い)。ポートは中断の前に Flush していて、EndRequest で付くヘッダー(OWIN のサインインの Cookie)が送られなかった。
  .NET Framework と同じく送らずに中断し、中断後のコードの書き込みは捨てる(2026-10-31、wt のログイン)。
- Thread.Abort が無い。ASP.NET は executionTimeout を超えた要求のスレッドを中断する。ポートは時間切れの印を付けて次の段階で
  "Request timed out." にする(2026-10-12。それまでは要求が終わらなくなっていた)。ページのコードは最後まで動く。
  IIS 10 で確かめた(2026-11-28、tests/RuntimeUnitTests/Stress/Lifetime の LifetimeTests「executionTimeout under load」): executionTimeout 2 秒・20 秒のページを 4 つ同時に送ると、
  IIS はどれも 500 で、ページのコードは先に進まない(4 つとも終わりの記録なし)。ポートも 500 だが、4 つともコードが最後まで動いてから答える。
- AppDomain の重ねたリサイクル。IIS は web.config・bin・App_Code・Global.asax の変更、UnloadAppDomain で新しい AppDomain をすぐ作り、次の要求は新しい
  アプリケーションが答え、古いアプリケーションは実行中の要求を終えてから Application_End で終わる(IIS 10 で確かめた。LifetimeTests「a restart while a request runs」:
  10 秒の要求の途中の変更の 1.5 秒後の要求は、新しいアプリケーションで先に終わる)。.NET の既定の AssemblyLoadContext はアンロードできないので、ポートのアプリケーションは
  ワーカー プロセス(WebFormsProcess)で、次のワーカーは古いワーカーが実行中の要求と Application_End を終えてから始まる。その間の要求は待ち受けソケットのキューで待ち、
  次のワーカーが答える(失われない。古いワーカーの keep-alive の接続の要求は 307 で来直す)。候補: 古いワーカーが終わり始めた時に次のワーカーを始め、新しい接続をそちらへ渡す
  (Linux は待ち受けソケットの共有、Windows は WindowsBroker の世代を 2 つ持つ)。
  あわせて見つけて直したポートの不具合(.NET との違いではない): 再起動・アイドル タイムアウト・ホストの停止で Application_End と InProc の Session_End が呼ばれなかった
  (HttpRuntime の解放の前にプロセスが終わっていた)。登録オブジェクトの Stop(false)・QueueBackgroundWorkItem の取り消しが、実行中の要求が終わるまで呼ばれなかった
  (IIS はすぐ呼ぶ)。ホストの停止(Ctrl+C・SIGTERM)でアプリケーションの終了の手順が何も動かなかった(IIS はアプリケーション プールのリサイクルで、要求の完了、Stop、
  Application_End HostingEnvironment の順)。2026-11-28。
- AppDomain のデータ(`.appDomain`、`.appPath`、`.appVPath`、`.appId`)。ポートはロード コンテキストに置いていて、`AppDomain.GetData` で見る
  コード(System.Web.Services の既定値、System.Configuration、アプリのライブラリ)が ASP.NET の外と判断した。AppDomain にも置く(2026-10-12)。
- IIS・http.sys の要求の制限(requestFiltering の本文 30,000,000 バイト・URL 4,096・クエリ 2,048、http.sys のパスの区切り 260)は Kestrel に無いか
  値・状態が違う(Kestrel の本文の上限は例外としてアプリに届く)。ホストが web.config の requestLimits で IIS と同じく拒否する(2026-10-12)。
- Kestrel のデュアルモードのソケットは IPv4 の接続元を `::ffff:a.b.c.d` で渡す。IIS の REMOTE_ADDR は `a.b.c.d`(2026-10-12)。
- ICU に無いカルチャ名(`new CultureInfo("xx-YY")`、Accept-Language の未知の言語で Culture="auto")。.NET Framework(Windows)は「Unknown Locale (xx-YY)」(表示名は OS・アプリケーション プールの言語:「不明なロケール (xx-YY)」)と不変カルチャに近いデータで作る。.NET(ICU)は「xx (YY)」と既定のロケールのデータ。LocaleProbe の auto-unknown-first(Linux)。
- 中立カルチャ(zh-Hans、de)の数値・日付の書式(Linux)。ICU の中立のロケールには通貨などが無い(`¤`)。カルチャ プロファイルに名前を挙げたもの(capture-culture.ps1 -Cultures)は FrameworkOnCore の System.Web が作る時に入る。
- カルチャ プロファイルの名前(EnglishName・NativeName)は capture-culture.ps1 を動かしたユーザーの表示言語のもの。IIS のアプリケーション プールのユーザーと違う言語だと、未知のカルチャの名前が違う。
- System.Data の式の中の double(`DataColumn.Expression` の `Convert(Amount, 'System.String')`、文字列との連結、RowFilter での文字列との比較)、DataSet.WriteXml・GetXml の double の R。.NET の System.Data・System.Xml が自分で書くので、アプリのコードを書き換えても届かない(`0.30000000000000004`。.NET Framework は `0.3`)。DataFileProbe(2026-10-19)。
- WCF のサービス(CoreWCF)の応答の double。DataContractSerializer(.NET の System.Runtime.Serialization・System.Xml)が最短の桁で書く(`3.142857142857143`。.NET Framework の WCF は R の 17 桁で `3.1428571428571428`)。値は同じ double に戻るので、クライアントは同じ値を受け取る。dotnet/samples の MultipleEndpoints(C#・VB)の Divide(22, 7)(2026-11-15)。
- WCF の ServiceHostFactory: .NET Framework はサービスの最初の要求で呼ぶ(互換モードではその要求の HttpContext.Current がある。side by side では null)。CoreWCF はサービスを起動時にすべて作るので、移植版はアプリの起動時に呼ぶ。HttpContext.Current を使うファクトリー(mojo の mojoServiceHostFactory の SiteUtils)は失敗しうる: ログに出して web.config のとおりに動かす(IIS 10 で記録、experiments/wf4c/wcf-oracle、2026-11-28)。
- WCF の OperationContext.Current: .NET の WCF はクライアントだけで、その OperationContext.Current は CoreWCF の操作の中では null(変換したサービスはクライアントの型でコンパイルされる)。移植版は操作の前にクライアントの型の OperationContext を要求から作る(内部のコンストラクターと _request: System.ServiceModel.Primitives 10.0.652802 に合わせる)。クライアントの Message は本文を知らないと ToString で "..." を書き、XML 宣言を付ける(.NET Framework は付けない)。CoreWCF の読み終わったメッセージの ToString も本文が "... stream ..." になるので、要求は形式化の前に写しを取る(2026-11-28)。
- CoreWCF の ServiceHostBase.ApplyConfiguration は CoreWCF 自身のホストでないと NullReferenceException(EnsureAuthorization)。CoreWCF は 1 つのアドレスに別々のバインドのインスタンスのエンドポイントを拒否する("A binding instance has already been associated to listen URI"。WCF 4 の既定エンドポイントで 2 つの契約を持つサービスが起動しなかった)。NetTcp を使うと HTTP のベースアドレスが分からないうちにディスパッチャーを作る("Could not find a base address that matches scheme http"): サイトのアドレスを渡す(2026-11-28)。
- WCF の WebServiceHost(WebServiceHostFactory): 契約が 2 つ以上で web.config にエンドポイントが無いサービスは活性化エラー(IIS 10 で観測、500)。移植版は契約ごとに既定エンドポイントを作っていた(2026-11-28)。
- Linux の FileSystemWatcher。監視中のフォルダーを消してから Dispose すると、inotify のインスタンスが閉じられずに残る(.NET 10。フォルダーを消さずに Dispose すれば閉じる)。inotify のインスタンスはユーザーごとに上限がある(多くのディストリビューションで 128)。FileChangesMonitor(System.Web のファイル変更通知)は既定でディレクトリごとに監視を作るので、ディレクトリを作っては消すアプリや、ディレクトリの多いアプリでは上限に近づく。上限に達すると FileCache の監視は始まらず、静的ファイルのキャッシュが効かなくなる(動作は正しいまま)。ランタイムの単体テストが CI(GitHub のランナー)で上限に達して見つかった(2026-11-15。テストは後片付けで監視を先に外すようにした)。
- Windows のドライブ付きのパスのリテラル(`Path.GetFileName(@"C:\inetpub\...\default.aspx")`)。Linux では区切りとみなされず、ファイル名がパス全体になる。変換器はデータから来るパスと区切りを書いたリテラルを WindowsPath.Native にするが、ドライブ付きのものは Linux に無いのでそのまま。ChangeExtension・Combine の結果の区切りも Linux では `/`。
- `DbProviderFactories.GetFactory` の名前の照合。.NET Framework は表(DataTable)で探すので、末尾の空白(U+0020・U+3000)と大文字小文字を無視した(`"System.Data.SqlClient "`、`"system.data.sqlclient"` が見つかる。先頭の空白・タブは見つからない。Windows PowerShell 5.1 で確かめた)。.NET は完全一致。
  変換器が web.config の connectionStrings の providerName を登録名にし(EF・アプリのコードが読む値)、ポートの SqlDataSource の ProviderName・web.config の DbProviderFactories・LINQ to SQL は .NET Framework と同じ照合で探す。
  アプリのコードが自分で書いた名前で GetFactory を呼ぶものは違うまま(WingtipToys VB の `providerName="System.Data.SqlClient "` で見つけた。2026-11-15)。
- .NET の型の private のメンバーへのリフレクション。DotNetOpenAuth 4.x は `UriParser` の private のフィールド(`m_Scheme` など)を書き換えて、パスの `.` を詰めない URI のパーサーを作る。.NET の `UriParser` にそのフィールドは無く、OpenId の UriIdentifier の型の初期化が失敗する(DotNetOpenAuth の InternalErrorException。OpenAuth を使うページすべて)。
  DotNetOpenAuth は Mono では別の道(`Type.GetType("Mono.Runtime")` が null でない時)を通るので、変換器がその呼び出しを DllFixes.MonoRuntimeFound に替える(dllCallReplacements。2026-11-15、WingtipToys VB)。
- ASP.NET Universal Providers(System.Web.Providers)1.x は .NET Framework の System.Data.Entity(EF 5 まで)の ObjectContext で書かれていて、EF 6 では MissingMethodException になる。変換器が Microsoft.AspNet.Providers.Core を同じ API で EF 6 の 2.0.0 にする(2026-11-15、WingtipToys VB)。
- Microsoft.Data.SqlClient の .NET 版は `\|DataDirectory\|` を展開しない(.NET Framework 版は展開した)。構成の接続文字列は、FrameworkOnCore の System.Data.SqlClient が展開するので値のまま返す。
- `ExternalException`(HttpException の基底)のメッセージが null の時。.NET は "External component has thrown an exception." を入れ、
  .NET Framework は Exception の "Exception of type '...' was thrown." のまま。Page の HttpUnhandledException(メッセージなし)で見つけた。
  FrameworkOnCore.Web の HttpException が .NET Framework の文を返す(2026-10-12)。
- `CallContext` の IllogicalCallContext(`HostContext`、`SetData`)。.NET Framework はスレッドのもの(await・タスクに流れない)。.NET には無く、
  ポートの代わりは AsyncLocal(流れる)だった。`HttpContext.Current` が await の後で null になった。スレッドのものにした(2026-10-12)。
- FileSystemWatcher の通知には変更の時刻が無い(処理した時刻だけ)。ASP.NET のネイティブのファイル監視は完了の時刻を持ち、監視を始める前の
  変更を除く。ポートは監視を始めた時のファイルの属性と比べる(2026-10-12)。
- System.Web という名前のアセンブリが .NET の共有フレームワークにもある(4.0.0.0、`HttpUtility` などの型転送だけ)。それを先に読んだプロセス(.NET の MSBuild など)には
  FrameworkOnCore の System.Web(10.0.29.0)を同じコンテキストに読み込めない。アプリ・ツールは deps.json で FrameworkOnCore のものを選ぶ(ビルドタスクのデザイナー
  ファイルの生成で見つけた。2026-10-12)。
- 往復テスト(tests/RuntimeUnitTests/RoundTrip、.NET Framework 4.8 の書いたものとの比較。2026-10-30)で見つけた、.NET のライブラリの違いで対応しないもの:
  DataTable の `RemotingFormat = SerializationFormat.Binary` を .NET は拒否する(設定も読み取りも InvalidEnumArgumentException。.NET 5 から。XML 形式は読める)。
  DataSet・DataTable の XML スキーマが列の型を .NET のアセンブリ名で書く(`msdata:DataType="System.Guid, System.Private.CoreLib"`)ので、ポートが書いた
  Guid などの列のある DataTable を .NET Framework は読めない(逆は読める)。XmlSerializer は DateTimeOffset・TimeSpan を書く(.NET Framework は空の要素)。
  .NET の System.Decimal は ISerializable で、object 型のフィールドの decimal を BinaryFormatter がオブジェクトとして書く(.NET Framework はプリミティブ。どちらも読める)。
  List<T> の容量(BinaryFormatter が書く配列の長さ)、DeflateStream の圧縮結果(zlib-ng)も違う。
- `DictionaryEntry.ToString`。.NET 5 から「[キー, 値]」を返す(.NET Framework は型の名前)。
- 例外のメッセージ(CoreLib・ほかのアセンブリの文言)。.NET は値を入れる(`The input string 'abc' was not in a correct format.`、`The given key 'x' was not present in the dictionary.`)、
  引数名を `(Parameter 'x')` と書く(.NET Framework は「\r\nParameter name: x」)、Regex の構文エラーは RegexParseException、Base64・Substring・PadLeft なども文が違う。
  `lblError.Text = ex.Message` のアプリでは画面に出る。BclProbe(samples/BclProbe)の Errors.aspx で約 60 件(2026-10-19)。
  コントロールのスイープ(RuntimeUnitTests の Web/ControlSweep、2026-11-28)でも、コントロールが出す例外ではこの 3 つだけが違った: 引数名の書き方
  (AccessKey="kk"、Width="-1px" など)、正しくない正規表現(ValidationExpression="[": RegexParseException と「Invalid pattern '[' at offset 1.」)、
  正しくない書式(DataFormatString="{bad": .NET は「Failure to parse near offset 1. Expected an ASCII digit.」を足す)。
- 通貨の負の数の書式(ICU)。en-US の `{0:C}` で -2 は ICU では「-$2.00」、.NET Framework と NLS では「($2.00)」。変換したアプリは Windows では UseNls なので同じ
  (コントロールのスイープで、UseNls なしのテストのホストでだけ違った)。Linux はカルチャ プロファイルの CurrencyNegativePattern による(未確認)。
- Unicode の版。.NET は新しい文字の分類を持つ(U+20BF ₿ は CurrencySymbol、.NET Framework は OtherNotAssigned)、StringInfo は拡張書記素クラスター(絵文字の ZWJ 列が 1 つ)、
  `\w` が新しい文字に合う。UTF-8 の不正なバイト列の置き換えの数(U+FFFD)も違う。
- Linux の照合(ICU)。Windows は UseNls で .NET Framework と同じ。Linux では `"abc".IndexOf("\0")` が 0、ゼロ幅の文字・ß と ss・カナの比較、並び順(`co-op` と `coop`、記号、全角)が違う。
- `Environment.NewLine`。Linux では `\n`(XmlSerializer のインデント、例外の文、WriteLine)。.NET Framework は常に `\r\n`。
- タイムゾーンの表示名。.NET は UI カルチャの名前(ICU)、.NET Framework は OS の言語の名前。Linux は IANA の ID(`TimeZoneInfo.Local.Id` が `Asia/Tokyo`)と歴史(東京は 1948〜51 年に夏時間があり SupportsDaylightSavingTime が真)。
  オフセットと変換は同じ: 変換器はコンテナ・systemd に元のサーバーのタイムゾーンを `TZ` で渡す(capture-culture.ps1 の TimeZone。無ければ変換したマシンの。2026-10-19。それまでコンテナは UTC だった)。
  Windows でも違う(nop の全操作で見つけた。2026-11-03): .NET Framework の `TimeZoneInfo.GetSystemTimeZones` の表示名は、プロセスの Windows の UI 言語の MUI
  (IIS のアプリケーション プールではシステムの言語: 日本語の Windows なら「(UTC+09:00) 大阪、札幌、東京」)。.NET は CurrentUICulture の MUI なので、要求ごとに
  UI カルチャを en-US にするアプリ(nopCommerce の作業言語)では英語の名前になる。Linux は ID も IANA(nop は設定に `Asia/Tokyo` を保存する。どちらの ID も
  .NET の FindSystemTimeZoneById で読める)。
- `CultureInfo.GetCultures`(Linux)。ICU の一覧(.NET Framework の Windows の一覧にある aa-DJ・arn-CL などが無く、ar-EH・bgc-IN などが多い)。カルチャ プロファイルに無い
  カルチャの EnglishName も ICU の名前(ar-PS が「Palestinian Territories」。Windows は「Palestinian Authority」)。nopCommerce の言語・通貨・価格表の画面のカルチャの一覧に出る
  (2026-11-03)。候補: プロファイルに元のサーバーの GetCultures の一覧と名前を記録し、FrameworkCultures で置き換える。
- ネイティブの Windows の関数(P/Invoke: user32・gdi32・kernel32 など)。Linux には無い(DllNotFoundException)。nopCommerce 1.90 の PDF(MigraDoc と PdfSharp 1.3 の GDI+ 版は、
  埋め込むフォントを user32 の GetDC と gdi32 の GetFontData で読む)が Linux で作れない。移植はしない(ライブラリの版を上げる: PDFsharp 6 は .NET 用の別の API)。
  変換レポートが `[Unsupported]` で知らせる(.NET Framework の DLL とアプリのアセンブリの P/Invoke。2026-11-03)。
  なお PdfSharp の測るための Graphics(`Graphics.FromHwnd(IntPtr.Zero)`: 画面)は FrameworkOnCore の System.Drawing が Linux で X のディスプレイを開いていた(libX11)。
  Windows と同じ 96 DPI・1024 x 768 の Graphics を返すようにした(2026-11-03。DrawingParity の Screen_graphics)。
- XmlSerializer の名前空間の宣言の順(`xmlns:xsi` と `xmlns:xsd`)、制御文字(.NET Framework は `&#x1;` で書き、.NET は例外)。XmlConvert・DataSet・XDocument の double の `R`(.NET Framework は 17 桁、.NET は最短。アプリのコードの XmlConvert.ToString は FrameworkNumbers.XmlText に置き換える)。
- `Math.Sin` などの結果の最後の桁(C ランタイムの違い。`Math.Sin(Math.PI)` が 1.22460635382238E-16 と 1.22464679914735E-16)。
- `System.Web.HttpUtility`。.NET の共有フレームワークにもあり、FrameworkOnCore の System.Web は .NET のものへ型転送している(.NET 10 でアプリの `HttpUtility` は System.Web.HttpUtility.dll のもの)。
  `ParseQueryString(...).ToString()` が空のキーの `=` を落とす(`b&=c` が `b&c`)。web.config の `httpRuntime encoderType`(AntiXssEncoder など)をアプリの `HttpUtility.HtmlEncode` が使わない(候補: FrameworkOnCore の HttpUtility を使う。CS0433 を避ける参照の仕方が要る)。
  .NET Framework 4.8 との差分ファジング(tests/RuntimeUnitTests/Fuzz の FuzzTests.The_application_s_HttpUtility_gives_NET_Framework_s_results。2026-10-30)で
  ほかに: `ParseQueryString(...).ToString()` が ASCII 以外を UTF-8 の `%e3%81%82` で書く(.NET Framework は `%u3042`)、先頭の空の組の `&` を書く。
  `UrlPathEncode` が DEL(U+007F)をそのまま残す(.NET Framework は `%7f`)、`//` か `\\` で始まるパスをホストとして扱い符号化しない。
  不正な UTF-8 の U+FFFD の数(`UrlDecode`)。`UrlEncode`・`UrlEncodeUnicode`・`UrlDecode`・`HtmlEncode`・`HtmlAttributeEncode`・`HtmlDecode`・`JavaScriptStringEncode` はほかは同じ。
- パスに使えない文字(`<`、`>`、`"`)。.NET Framework のファイルの API は先に検査して ArgumentException(Illegal characters in path)、.NET はシステムに任せる
  (Windows は IOException、Linux では使える文字なので見つからない)。Xml コントロールの DocumentSource などで見つけた。
- OLE DB(System.Data.OleDb)は Windows のみ。Linux ではパッケージに実装が無い(`OleDbFactory.Instance` が null)。AccessDataSource(Access のファイル)は
  Linux では使えない。FrameworkOnCore.Web は NullReferenceException ではなく PlatformNotSupportedException で知らせる(2026-10-11)。

パッケージの版の違い(.NET Framework と .NET の違いではないもの)も、ここには載せません。
- 例: imis の System.Data.SQLite.Linq.dll が使う `SQLiteConnection.ParseConnectionString` は、置き換えた System.Data.SQLite 1.0.119 で変わっている。

## 候補の見つけ方と更新

次のどれかで見つけたら、この一覧に足します(見つかった所も書く)。移植したら「移植済み」に移します。

- 変換レポートの `[Unsupported] <DLL>: members that neither .NET 10 nor the compatibility assembly has`。そのメンバーのアセンブリが .NET にもあれば候補。
- API の解析で「動きが違う」の部品。
- 元のアプリとの比較(ParityTest、IIS との比較)で見つかった違いのうち、ライブラリの動きの違いによるもの。
- .NET Framework のアセンブリと、.NET 版・移植版の公開 API の比較(MetadataLoadContext で両方の公開メンバーを並べて差を取る)。
