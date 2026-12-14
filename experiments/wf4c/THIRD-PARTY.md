# サードパーティ製の部品は変換後にどうなるか

Web Forms のアプリでよく使われるサードパーティ製の部品を、1 つずつ小さなアプリ(samples/thirdparty/&lt;名前&gt;)に入れて、
変換して動かした結果です(2026-12-15、w2l.34、Windows)。

各部品の結果は、カタログ(src/FrameworkOnCore.Analysis/catalog/components.json の `libraries`)にも入れました。
解析のレポート(API-ANALYSIS.md)の「ほかのライブラリ」の表の「変換後」の列に出ます。

## 調べ方

- サンプル: .NET Framework 4.8 の Web Forms のプロジェクトで、部品をふつうの使い方で使います。
  web.config の登録はパッケージが書くとおりにしました。
  - ページは、使い方の段階ごとに「ok: 結果」か「FAILED: 例外」を 1 行ずつ出します(ProbeReport.cs)。
  - 作り方: `python -I samples/thirdparty/new-sample.py <名前> <パッケージ>=<版>:<フォルダー>`。
    プロジェクトと packages.config を書き、パッケージは nuget.org から samples/thirdparty/packages(コミットしない)に取ります。
- 実行: `.\experiments\wf4c\thirdparty-probe.ps1 -Name <名前> [-Pages /Default.aspx,/Export.aspx]`。次を順に行います。
  1. パッケージを取る
  2. 元のプロジェクトを MSBuild でビルドする
  3. 解析する
  4. 既定の選択で変換する
  5. 変換したアプリをこのマシンで動かし、ページを要求する
- 使ったもの: 登録なしで nuget.org から取れるパッケージだけです。
  - 商用の部品(Telerik、DevExpress、Crystal Reports、Infragistics など)は入手に登録が要るので、試していません(下の「未確認」)。
- データベースのサーバーは用意していません。
  - 接続できない先に接続して、どこまで進むかを見ました。プロバイダーを読み込み、設定を読んで、接続で失敗すれば想定どおりです。
  - SQLite はファイルなので、実際に読み書きしました。
- 「同じ」の根拠: MySQL は、元のアプリを IIS 10 で動かして、同じ答えになることを確かめました。
  ほかは、ページが段階ごとに期待どおりの結果を出したことで判断しました(IIS の答えとの比較はしていません)。

## 結果

| 部品(パッケージと版) | 結果 | 確かめたこと | 気をつけること |
|---|---|---|---|
| ELMAH(elmah.corelibrary 1.2.2) | 動く | web.config のモジュールとハンドラー、ErrorSignal での記録、処理されない例外の記録、elmah.axd の一覧(メモリーのログ) | JScript で書いたエラーフィルター(`<errorFilter>` の `jscript`)は .NET に JScript がないので動かない。ログの保存先に MySQL・PostgreSQL・Oracle などを使うときは、そのプロバイダーも要る |
| log4net 2.0.15 | 動く | web.config の設定(XmlConfigurator)、ファイル(RollingFileAppender)とメモリーへの出力、レベルの絞り込み、ThreadContext のプロパティ | 変換でパッケージの .NET 用のビルドが使われる |
| EPPlus 4.5.3.3(LGPL の最後の版) | 動く | Excel ファイルの作成、読み込み、計算式の計算、書式、列幅の自動調整、ダウンロード | 列幅の自動調整は System.Drawing で文字の幅を測る。Linux では FrameworkOnCore の System.Drawing(SkiaSharp)とフォントを使う |
| iTextSharp 5.5.13.3(+ BouncyCastle 1.8.9) | 動く | PDF の作成(段落、表、標準フォント)、読み込みと文字の取り出し、ダウンロード | .NET Framework 用の DLL のまま動く。ライセンスは AGPL(元のアプリと同じ条件) |
| System.Data.SQLite 1.0.115.5(+ EF6) | 動く | データベースの作成と読み書き(ADO.NET)、Entity Framework 6 の読み込みと追加 | 変換で 1.0.119 に上がる(.NET 用と Linux 用のネイティブ DLL がある版)。`\|DataDirectory\|` は App_Data に展開される |
| Oracle.ManagedDataAccess 19.18.0(+ EF6) | 動く(接続は未確認) | web.config の DbProviderFactories と oracle.manageddataaccess.client の登録、コマンドとパラメーター、接続(サーバーがないので ORA-12541 で失敗: 想定どおり)、Entity Framework 6 のプロバイダー | .NET Framework 用の DLL のまま動く。変換のレポートに出る System.Data.Entity の型(94 件)は Entity Framework 4・5 向けの部分で、EF6 では使わない。.NET 用には Oracle.ManagedDataAccess.Core がある(公開情報) |
| MySql.Data 6.9.12(+ MySql.Data.Entity.EF6) | 動く(接続は未確認) | web.config の登録、接続文字列、コマンドとパラメーター、接続(失敗: 想定どおり)、Entity Framework 6 のプロバイダー。IIS 10 の元のアプリと同じ答え | サンプルの EF6 の問い合わせは「DbConfiguration が先に使われた」で失敗するが、IIS の元のアプリも同じ(サンプルの書き方による EF6 の動き)。変換のレポートに出る System.Configuration.Install の型はインストーラーの部分で、Web アプリでは使わない |
| Npgsql 4.1.14(+ EntityFramework6.Npgsql) | 動く(接続は未確認) | web.config の登録、接続文字列、コマンドとパラメーター、接続(失敗: 想定どおり)、Entity Framework 6 のプロバイダー | 変換でパッケージの .NET 用のビルド(netcoreapp3.0)が使われる |
| ReportViewer(Microsoft.ReportingServices.ReportViewerControl.WebForms 150.1782.0) | **動かない** | 変換とビルドはできる。ReportViewer コントロールのページは 500、LocalReport.Render での PDF・Excel・Word の出力も失敗 | 下の「ReportViewer」 |

### ReportViewer

- 起きること: レポートを処理するとき(コントロールでの表示も、LocalReport.Render での出力も)、ReportViewer が式を評価する
  ための別の AppDomain を作ろうとします。.NET にない `AppDomainSetup.ActivationArguments` で止まります。
  - 例外: `MissingMethodException: Method not found: 'Void System.AppDomainSetup.set_ActivationArguments(...)'`
- 変換のレポートにも出ています: Microsoft.ReportViewer.Common.dll の「.NET 10 にも互換アセンブリにもないメンバー」
  (AppDomain.CreateDomain、ApplicationTrust、ObjRef など)。
- .NET には AppDomain を複数作る仕組み自体がない(.NET の文書「.NET Framework から .NET への移植: AppDomain」)ので、
  ポートの互換アセンブリで補うのは難しいです(大きさ L、見通しが立っていない)。
- 移行するときの選び方(未確認。公開情報と推測):
  - レポートの部分を別の仕組みに作り直す。
  - レポートだけ Windows の IIS(.NET Framework)に残す。
  - コミュニティの移植(ReportViewerCore.NETCore など。WebForms のコントロールはなく、LocalReport での出力だけ)を試す。

## 未確認(入手に登録が要るもの)

| 部品 | 見込み | 根拠 |
|---|---|---|
| Crystal Reports(CrystalDecisions.*) | 動かない見込み | 実行環境(SAP Crystal Reports runtime)は .NET Framework 用(推測。試していない) |
| Telerik UI for ASP.NET AJAX(Telerik.*) | 分からない | DLL は変換で .NET 用に参照を付け替える(変換器の DLL の付け替え)。.NET にない API を使う所は、変換のレポートに「.NET 10 にも互換アセンブリにもない型・メンバー」として出る。そこを通る機能が動かない |
| DevExpress ASP.NET Web Forms(DevExpress.*) | 分からない | 同上 |
| Infragistics(Infragistics*) | 分からない | 同上 |

これらは、変換のレポート(CONVERSION-REPORT.md)の `[Unsupported] <DLL>: type references ...` と `members ...` の行を見れば、
.NET にないもののうちどれを使っているかが分かります。
ただし、そこを通る機能がアプリで使われるかは、動かして確かめる必要があります。

## まだしていないこと

- Linux での確認。thirdparty-probe.ps1 は Windows で変換したアプリを動かします。
  - Linux で気をつける所: SQLite のネイティブ DLL は変換で上げた版に Linux 用があります。EPPlus は System.Drawing とフォントを使います。
- データベースのサーバー(Oracle、MySQL、PostgreSQL)との実際の接続。
- IIS の元のアプリとの答えの比較(MySQL 以外)。
