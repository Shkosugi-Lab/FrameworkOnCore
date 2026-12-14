# 既知の差の分類

コーパス(corpus/probes.json の `known`)とテストの既知の差の一覧(known-differences.json、*Allowed.cs)に載っている差を、
2 つに分けたものです(2026-12-11)。

- **(a) 対応しない**: .NET と .NET Framework、Linux と Windows の違いそのもの。ポートの外(.NET のランタイム・ライブラリ、ICU、OS)にあり、
  合わせるとほかが壊れるか、合わせる手段がない。理由と、あれば公開の文書。
- **(b) ポートで合わせられる**: ポート(FrameworkOnCore.Runtime、FrameworkOnCore.Compat、変換器)の範囲で合わせられるもの。
  済んだものと、残したもの(大きさの見積もり: S = 1 日以内、M = 数日、L = 1 週間以上)。
  「方針」は、技術的にはできるが、ライセンスなどで既定ではしないと決めたもの。

調べ方: IIS の答え(samples/&lt;Probe&gt;/golden-webforms.json)と、corpus/_out の実行ログ(&lt;Probe&gt;.windows.log、.linux.log)、
プローブのページのコードを .NET 10(UseNls)で動かした結果を比べた。変換器の書き換え(FrameworkNumbers の double・float の文字列化、
FrameworkParsing、FrameworkCultures)で合うようになったものは、既知の差に残っていないので載せていない。

## まとめ

| 一覧 | 件数 | (a) | (b) 済 | (b) 残り | (b) 方針 |
|---|---|---|---|---|---|
| コーパス BclProbe(numbers、strings、errors、cultures、serialization) | 22 | 18 | 0 | 3 | 0 |
| コーパス DataFileProbe(data、Linux の files) | 4 | 4 | 0 | 0 | 0 |
| コーパス LocaleProbe(auto-zh-cn、auto-zh-hk、form-ja-JP、Linux の auto-unknown-first) | 3 | 1 | 0 | 0 | 2 |
| RuntimeUnitTests Fuzz/Allowed.cs | 10 | 8 | 0 | 2 | 0 |
| RuntimeUnitTests RoundTrip/Allowed.cs | 13 | 13 | 0 | 0 | 0 |
| RuntimeUnitTests Security/Attack(Allowed.cs、StepAllowed.cs) | 4 群 | 3 群 | 0 | 1 群 | 0 |
| RuntimeUnitTests Security/Settings/SettingsAllowed.cs(Unsupported) | 8 | 1 | 1 | 6 | 0 |
| RuntimeUnitTests Web/ControlSweep | 5 | 5 | 0 | 0 | 0 |
| WebControlsParity | 8 | 8 | 0 | 0 | 0 |
| MobileParity | 4 | 4 | 0 | 0 | 0 |
| DataVisualizationParity | 7 | 6 | 0 | 1 | 0 |
| DrawingParity | 23 | 19 | 0 | 4 | 0 |
| DataServicesClientParity | 14 | 1 | 0 | 13(1 項目) | 0 |
| PORT-CANDIDATES.md「移植では対応できないもの」 | 下の表 | | | | |

(件数は一覧の項目数。コーパスは差の種類の数で、「—」の 1 件は変換器が合わせているはずのもの。)

## コーパス

### BclProbe

| 差 | スナップショット | 分類 | 理由 |
|---|---|---|---|
| 解析の例外のメッセージに値が入る(`The input string 'abc' was not in a correct format.`、`String '1' was not recognized as a valid Boolean.`、`The given key 'missing' ...`、`... Key: k`) | numbers、errors、cultures | (a) | CoreLib の文言。例外のメッセージは API の契約ではなく版で変わる(Exception.Message の文書: 「メッセージに頼らない」)。.NET は診断のために値を入れた。合わせるには CoreLib の例外をすべて包み直すことになる。アプリの比較は FOC1101 が知らせる |
| 引数名の書き方(`(Parameter 'x')`、.NET Framework は `\r\nParameter name: x`)、ArgumentOutOfRange の文(`totalWidth ('-1') must be a non-negative value.`) | numbers、strings、errors、cultures | (a) | CoreLib の ArgumentException.Message(.NET Core 3.0 で変わった)。同上 |
| ほかの例外の文(Guid、Base64、Normalize、Array.Copy、InvalidCast が型を書く、Overflow、TypeLoad、FileNotFound、Path.GetFullPath("")、string.Replace("")、DataTable の空白 2 つ、`Field<int>` の `DBNull. Value`) | strings、errors | (a) | 同上(CoreLib、System.Data、System.Linq の .NET の文言) |
| Regex の構文エラーが RegexParseException(`Invalid pattern '(a' at offset 2.`)、タイムアウトの文(`RegEx` と `Regex`) | strings | (a) | System.Text.RegularExpressions(.NET 5 で RegexParseException、ArgumentException の派生なので catch は同じ) |
| `string.Format` の不正な書式に位置が付く(`Failure to parse near offset 1.`) | errors | (a) | CoreLib |
| `Exception.ToString` の内側の例外の書き方、`AggregateException.Message` に内側のメッセージ、`Exception.Source` が `System.Private.CoreLib` | errors | (a) | CoreLib。アセンブリ名は .NET の構成そのもの |
| `"abc".LastIndexOf("")` が 3(.NET Framework は 2) | strings | (a) | .NET 5 の破壊的変更「LastIndexOf の空の検索文字列の扱い」(learn.microsoft.com/dotnet/core/compatibility/core-libraries/5.0/lastindexof-improved-handling-of-empty-values) |
| `ToTitleCase`(nl-NL)の `IJssel`(.NET Framework は `Ijssel`) | strings | (a) | .NET の TextInfo(マネージドの実装、UseNls でも同じ)がオランダ語の IJ を 1 字として扱う |
| Unicode の版(U+20BF などの分類、IsLetter、IsSymbol、`\w`) | strings | (a) | .NET は Unicode 15 以降、.NET Framework は Unicode 8 の表。CoreLib のデータ |
| StringInfo が拡張書記素クラスター(絵文字の ZWJ 列が 1 つ) | strings | (a) | .NET 5 の破壊的変更(StringInfo と TextElementEnumerator が UAX #29 の拡張書記素クラスターに従う) |
| 不正な UTF-8 の U+FFFD の数 | strings | (a) | .NET Core 3.0 の破壊的変更(Unicode の推奨: 最大の不正な部分列ごとに 1 つ) |
| `Dictionary` を列挙中に Remove しても例外にならない | errors | (a) | .NET Core 3.0 の変更(Remove・Clear は列挙を無効にしない)。意図したもの |
| パスに使えない文字(`a|b`)を先に検査しない | errors | (a) | .NET Core 2.1 からパスの検査はシステムに任せる(ファイルの I/O の文書「パスの形式」)。Windows は IOException、Linux では使える文字 |
| `Math.Sin(Math.PI)` などの最後の桁 | numbers | (a) | C ランタイムの数学関数の違い |
| DataTable の式の double(`Expression column = [0.33000000000000007]`)、DataSet の GetXml・WriteXml・XDocument・XPath・XmlSerializer の double の `R`、DataContractJsonSerializer の double と float(`0.33333334`、.NET Framework は `0.333333343`) | errors、serialization | (a) | .NET Core 3.0 の浮動小数点の書式の変更(最短の往復できる文字列。dotnet ブログ「Floating-Point Parsing and Formatting improvements in .NET Core 3.0」)を、.NET の System.Data・System.Xml・System.Runtime.Serialization が内部で使う。アプリのコードの呼び出しではないので変換器の書き換えが届かない。どちらも同じ値に読める。合わせるには各シリアライザーを移植することになる(L、利益が小さい) |
| XmlSerializer の `xmlns:xsi` と `xmlns:xsd` の順、制御文字(`&#x1;`)を書かずに例外 | serialization | (a) | .NET の XmlSerializer と XmlWriter(CheckCharacters)。属性の順は XML として同じ |
| タイムゾーンの表示名(`東部標準時` と `Eastern Standard Time`、UTC の `Coordinated Universal Time`) | cultures | (b) Windows は対応済み、Linux は (a) | Windows: .NET は表示名を、TimeZoneInfo を作ったときの CurrentUICulture の MUI から取って持ち続ける(.NET 5 以降の文書「TimeZoneInfo.DisplayName」)。.NET Framework はプロセスの UI 言語(MUI_PREFERRED_UI_LANGUAGES: IIS のアプリ プールのアカウントでは Windows の既定の UI 言語)の MUI から取る。互換アセンブリの FrameworkTimeZones が Windows の既定の UI 言語の tzres.dll.mui から名前を返し、変換器が DisplayName・StandardName・DaylightName の呼び出しを書き換える(2026-12-14。be のすべての操作で IIS 10 と一致)。なお be の設定の Manitoba は、Windows の更新で IIS の答え自体が英語から日本語に変わっていた(11-02 の正解が古かった。採り直して 3 行だけが変わった)。Linux: ゾーンが IANA のもので名前も ICU のもの。合わせるには ID と名前の表が要る |
| `HttpUtility.ParseQueryString(...).ToString()` が空のキーの `=` を落とす(`b&=c` が `b&c`) | serialization | (b) 残り(M) | アプリの HttpUtility は .NET の共有フレームワークのもの(FrameworkOnCore の System.Web が型転送している)。FrameworkOnCore の System.Web には .NET Framework と同じ HttpUtility の実装があるが、型転送をやめると System.Web.HttpUtility.dll と型が衝突する(CS0433)。参照の組み方の見直しが要る。Fuzz/Allowed.cs の 2 件も同じ |
| `parent of zh-TW`(zh-CHT) | cultures | — | 変換器が CultureInfo.Parent を FrameworkCultures.Parent に替える。ログの最初の 5 件に出ていないので、再実行で確かめる |
| Linux: `IndexOf("\0")`、`StartsWith("\0")`、ゼロ幅の文字、ß と ss の大文字小文字を無視した比較、並び順 | strings(Linux) | (a) | ICU と NLS の照合の違い(.NET 5 の破壊的変更「Globalization APIs use ICU libraries on Windows」、learn.microsoft.com/dotnet/core/extensions/globalization-icu)。Windows は UseNls で .NET Framework と同じ。Linux には NLS がない |
| Linux: ar-SA の日付が `15/09/1447`(.NET Framework は `15/09/47`) | cultures(Linux) | (b) 残り(M、要調査) | ar-SA の既定の暦は UmAlQura。カルチャ プロファイルから作る ICU のデータ(deploy)がグレゴリオ暦の書式だけを置き換え、イスラム暦の書式は ICU のもの(年 4 桁)のままと推定。Linux で確かめていない |
| Linux: XML・例外の文の改行が `\n` | serialization(Linux) | (a) | Environment.NewLine は Linux では `\n`(.NET の文書) |

### DataFileProbe

| 差 | スナップショット | 分類 | 理由 |
|---|---|---|---|
| DataTable の式・RowFilter・Compute の double(`Convert(Amount, 'System.String')`、`0.30000000000000004`、StDev の桁) | data | (a) | 上の浮動小数点の書式の変更を System.Data が内部で使う。FOC1107 が知らせる |
| ConstraintException の文の空白 2 つ、GetXml の長さ(double の桁) | data | (a) | System.Data の .NET の文言と書式 |
| Linux: ファイル名の並び(`_x.txt` と `.hidden`)、Array.Sort の照合 | files(Linux) | (a) | ICU の照合 |
| Linux: ドライブ付きの Windows のパスのリテラル(`Path.GetFileName(@"C:\inetpub\...\default.aspx")`、ChangeExtension・Combine の区切り) | files(Linux) | (a) | Linux の Path は `\` を区切りとしない(.NET の文書「ファイル パスの形式」)。変換器はドライブのないものを WindowsPath に替える。ドライブ付きのものは Linux に無いパス |

### LocaleProbe

| 差 | スナップショット | 分類 | 理由 |
|---|---|---|---|
| zh-CN・zh-HK の英語名(`Chinese (Simplified, PRC)`、`Hong Kong S.A.R.`) | auto-zh-cn、auto-zh-hk | (b) 方針 | .NET Framework の mscorlib の名前。.NET(NLS でも)は Windows・ICU の名前(`Mainland China`、`Hong Kong SAR`)。変換器の `--language-packs framework`(Windows のみ)で Microsoft の言語リソースから入れられるが、ライセンスのため既定にしない |
| Calendar の前月・翌月のボタンの title(`前月を表示` と `先月へ移動`) | form-ja-JP | (b) 方針 | System.Web の日本語は FrameworkOnCore の訳(Microsoft の言語パックの文をそのまま使わない)。`--language-packs framework` で Microsoft の言語パックの文になる |
| Linux: ICU に無いカルチャ(xx-YY)の名前とデータ | auto-unknown-first(Linux) | (a) | Windows は「不明なロケール」と不変カルチャに近いデータで作り、ICU は `xx (YY)` と既定のロケールのデータで作る(.NET の文書「Globalization and ICU」: 未知のカルチャ) |

## テストの一覧

| 一覧 | 項目 | 分類 | 理由 |
|---|---|---|---|
| Fuzz/Allowed.cs | 不正な UTF-8 の U+FFFD、UrlTokenDecode のパディング(Convert.FromBase64)、Uri の孤立したサロゲート(2 件)、RequestValidation の Unicode の分類(2 件)、FixUpPhysicalDirectory(Path.GetFullPath)、VirtualPathEquals(ICU の比較) | (a) | .NET の Encoding、Convert、Uri、Unicode のデータ、Path、照合 |
| Fuzz/Allowed.cs | UrlPathEncode の DEL・`//`、ParseQueryString の ToString | (b) 残り(M) | 上の HttpUtility の型転送(BclProbe と同じ) |
| RoundTrip/Allowed.cs | Hashtable の順(ハッシュのランダム化)、CultureInfo の書き方、DataTable のスキーマの型名、List の容量、decimal の ISerializable、DeflateStream(zlib-ng)、double・float の文字列、-0、XmlSerializer(xmlns の順、DateTimeOffset・TimeSpan)、タイムゾーン(2 件)、DataTable の Binary 形式 | (a) | .NET の CoreLib・System.Data・System.Xml・System.IO.Compression。どれも互いに読める(Binary 形式は .NET 5 から拒否: 文書の破壊的変更) |
| Security/Attack | Kestrel が RFC 9112 に従って拒否するもの(400・505、ヘッダーの前の空白、行の折り返し、Content-Length の重複、絶対形式のホスト)、ヘッダーの上限、本文の上限・速度 | (a) | ASP.NET Core の Kestrel の仕様(セキュリティのための拒否)。どちらも拒否する |
| Security/Attack | 8.3 名・末尾の `.`、パス情報、拡張子の無いファイル、ファイル システムの拒否、壊れた web.config の状態コード、OPTIONS *、Cookie の UTF-8、ヘッダー名の `:`、状態の説明の CR LF | (a) | IIS のネイティブのモジュールと http.sys のコード(ポートに無い)。どちらもファイルを返さず、ヘッダーを注入しない。状態の番号だけが違う |
| Security/Attack | .NET の appsettings.json を返さない | (a) | ポートの方針(変換したアプリの秘密を守る) |
| Security/Attack | Response.Redirect の本文の Content-Type(クラシック パイプライン) | (b) 残り(S) | ハンドラーの Content-Type を使う IIS のクラシック モードの動き。クラシック モードのアプリが少ないので残す |
| Security/Settings Unsupported | 匿名ユーザーのアカウント(anonymousAuthentication@userName) | (a) | Windows のアカウントがない(Linux)・ログオンしない |
| Security/Settings Unsupported | serverRuntime、allowKeepAlive="false"、ドキュメントのフッター(3 件)、useOriginalURLEncoding="false" | (b) 残り(各 S〜M) | ポートが適用していない IIS の設定。変換レポートが知らせる。使うサイトが見つかってから |
| Security/Settings Unsupported | removeServerHeader | (b) 済 | WebFormsMiddleware は OnStarting で Server ヘッダーを消していたが、Kestrel は OnStarting の後に(Server が無ければ)自分の Server ヘッダーを足すので消えなかった(空の値を入れても `Server:` が出る。確かめた)。UseWebFormsIis が KestrelServerOptions.AddServerHeader を切り、`Server: Kestrel` を自分で書く。removeServerHeader の URL には書かない。SettingsTests の v0413 が IIS の答えと同じになり、Unsupported から外した。変換レポートも「適用する」に |
| Web/ControlSweep | ScriptPath のフォルダーの版、正しくない正規表現、正しくない書式、Linux の通貨と AM/PM(2 件) | (a) | アセンブリの版(ポートは 10.0.29.0)、.NET の Regex・String.Format の文、ICU(テストのホストにカルチャ プロファイルが無い) |
| WebControlsParity | ArrayList の文、AJAX のアセンブリの版、ScriptPath の版、パスの文字、CAS の PermissionSet、Hashtable の順、Linux のパスの区切り、Linux の OLE DB | (a) | 同上。CAS と OLE DB(Linux)は .NET に無い |
| MobileParity | デザイナーのアダプター、InvalidCast の文、アセンブリの版、文字列のハッシュ値 | (a) | Visual Studio のデザイナーは移植しない、CoreLib の文言、版、ハッシュのランダム化 |
| DataVisualizationParity | BuildNumber(版)、Linux の書式(ICU)、Linux のフォント(Liberation)2 件、ハンドラーの一時フォルダー、Linux のシリアライズの PNG | (a) | 版、ICU、Linux のフォントと Skia のエンコーダー |
| DataVisualizationParity | Linux で EMF・EMF+ を書かない | (b) 残り(L) | ポートの System.Drawing(Skia)にメタファイルの記録が無い |
| DrawingParity | SystemColors、SystemIcons、印刷、HDC・HWND、フォント、ToolboxBitmap、DarkSeaGreen、例外の ParamName・文言(5 件)、Warp の不定な結果、ImageFormat.ToString、DllName の CAS、メタファイル ヘッダーの未初期化の値、PrintController、SupportsColor | (a) | Linux に無いもの(テーマ、シェル、GDI、CUPS の既定)、.NET の System.Drawing.Primitives、GDI+ 自身の不定な値、CAS |
| DrawingParity | Linux の曲線の平坦化(GraphicsPath・Region)、メタファイルの列挙・再生、GetHalftonePalette などの NotImplemented、シグマ ベルの係数 | (b) 残り(各 M〜L) | GDI+ の算法を Skia の上に書き直すもの。図を描くアプリでは画素の差にとどまる |
| DataServicesClientParity | v5: SendingRequest の Content-Length | (a) | .NET の HttpWebRequest |
| DataServicesClientParity | v4: 4.0 のクライアントの動き(13 件: Content-ID、$filter の括弧、ResolveName、投影、メッセージ…) | (b) 残り(L) | ポートは 4.0 のアプリにも 5.x のクライアント(同じ API)を使う。4.0 の動きを別に持つのは大きい。送る要求とサービスの受け取りは同じ |

## PORT-CANDIDATES.md の「移植では対応できないもの」

ここに挙がっているものは、次を除いて (a)(.NET のランタイム・ライブラリ、OS の違い)です。

- (b) 残り: AppDomain の重ねたリサイクル(次のワーカーを先に始める。M〜L)、HttpUtility の型転送(上、M)、
  `CultureInfo.GetCultures` の一覧と名前(Linux。プロファイルに一覧を記録して FrameworkCultures で置き換える。M)、
  タイムゾーンの表示名(Linux のみ。Windows は済み。上、M)、`DbProviderFactories.GetFactory` をアプリが自分の名前で呼ぶもの(変換器の書き換え。S)。
- (b) 済(PORT-CANDIDATES に「対応済み」「直した」とあるもの): ExternalException のメッセージ、CallContext、AppDomain のデータ、
  Response.End、executionTimeout、requestLimits、double・float の文字列化、DotNetOpenAuth、Universal Providers、`|DataDirectory|`、
  Graphics.FromHwnd など。

## 未対応で残したもの(大きさ)

| 項目 | 大きさ | 必要なこと |
|---|---|---|
| アプリの HttpUtility を FrameworkOnCore のものに | M | System.Web の型転送をやめ、System.Web.HttpUtility.dll との CS0433 を避ける参照の組み方(変換したプロジェクトとパッケージ) |
| タイムゾーンの表示名(Linux) | M | Windows は済み(FrameworkTimeZones と変換器の書き換え)。Linux はカルチャ プロファイルに Windows の ID と名前の表を記録して FrameworkTimeZones で返す |
| アプリの再起動中に届いた要求への 307 | M | web.config などが変わってアプリが再起動する間に届いた要求に、ポートは「同じ URL へ 307(Connection: close)」を返し、次のワーカーで答え直させる(WebFormsMiddleware、ListenerHandoff)。IIS は要求を次の AppDomain に渡すので、クライアントには 307 が見えない。ブラウザや既定の HttpClient はたどるので同じ答えになるが、リダイレクトをたどらないクライアント(fetch の redirect: "manual"、HttpClient の AllowAutoRedirect = false)には 307 が見える。合わせるには要求を古いワーカーで持ったまま次のワーカーへ中継する(重ねたリサイクルと同じ仕組み)。比較ツール(ParityTest)は、この 307 だけを送り直す(be の gallery-all が、BlogEngine が設定を web.config に書いた直後にときどきこれを受けた。2026-12-14) |
| Linux の ar-SA などの既定の暦がグレゴリオ暦でないカルチャの日付の書式 | M | カルチャ プロファイルから作る ICU のデータで、その暦の書式も置き換える(まず Linux で確かめる) |
| IIS の設定の未対応(serverRuntime、allowKeepAlive、ドキュメントのフッター、useOriginalURLEncoding) | 各 S〜M | ホストのミドルウェアに足す |
| Redirect の Content-Type(クラシック パイプライン) | S | クラシック モードのとき、ハンドラーの Content-Type を残す |
| Linux の System.Drawing のメタファイル、曲線、ハーフトーン | L | GDI+ の算法を Skia の上に |
| WCF Data Services の 4.0 のクライアントの動き | L | 4.0 の動きを別の経路で持つ |
