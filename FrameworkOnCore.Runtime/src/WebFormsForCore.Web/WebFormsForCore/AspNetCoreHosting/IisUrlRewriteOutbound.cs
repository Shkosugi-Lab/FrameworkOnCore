#if NETCOREAPP

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Core = Microsoft.AspNetCore.Http;

namespace System.Web.Hosting
{
	/// <summary>An answer URL Rewrite's outbound rules refused (500.52, 500.53): IIS's page for it, without the custom headers.</summary>
	internal sealed class IisOutboundRefused { }

	internal sealed partial class IisUrlRewrite
	{
		/// <summary>
		/// URL Rewrite's outbound rules (system.webServer/rewrite/outboundRules: the server's, the web.config files', inherited as
		/// the inbound rules are: the parent's first, clear, remove; preConditions and customTags the same), as IIS 10 with URL
		/// Rewrite 2.1 runs them. Its reference (url-rewrite-module-20-configuration-reference) and what IIS answered
		/// (tests/RuntimeUnitTests/Security/iis-golden/iis-outbound.json, OutboundTests) say:
		/// <list type="bullet">
		/// <item>A rule of a response header (match serverVariable="RESPONSE_X_Name", "_" a "-"): each of the header's values
		/// matched (an absent header one empty value: "^$" makes it), the value replaced (replace="false": another header of
		/// the rule's value added). Every answer's, IIS's error pages' too, after IIS's custom headers (the rule sees
		/// X-Powered-By) and its compression's.</item>
		/// <item>A rule of tags (filterByTags A, Area, Base, Form, Frame, Head, IFrame, Img, Input, Link, Script: the
		/// reference's attributes; CustomTags: customTags' tag and attribute): each such attribute's value (as written, its
		/// entities not decoded; quoted or not; every one, a tag's second href too; in a script's or a textarea's text too, not
		/// in a comment) matched, replaced by the value whole. The rules of tags one after another are a chain on each
		/// value: the next one matches the one before's value; stopProcessing after a rule that rewrote ends the chain (an
		/// action None's does not).</item>
		/// <item>A rule of the body (no filter): its pattern's every match in the body (occurrences: the first so many)
		/// replaced by the value; the rules after it see its output; its stopProcessing ends the rules after it, whether it
		/// matched or not.</item>
		/// <item>Any answer's body whatever its type (a precondition chooses: RESPONSE_CONTENT_TYPE, RESPONSE_STATUS, the
		/// request's variables), not IIS's error pages' (the application's are rewritten); a page flushed: each part
		/// rewritten as it is sent, chunked (a match of the body cut by a flush is not one); else the whole answer and its
		/// Content-Length. A static file's range: the whole file rewritten, then the range of it (Content-Range's length
		/// the rewritten one's); its HEAD the rewritten length.</item>
		/// <item>The body's bytes read as UTF-8 (a byte that is none: as Latin-1), what a rule writes as UTF-8, the rest as
		/// it was.</item>
		/// <item>An answer IIS's compression compresses (static, dynamic) with a rule of the body to run: 500.52. A
		/// reference beyond the groups ({R:n}, {C:n}), a rule without a name, a precondition or custom tags that are not
		/// there, occurrences with tags or a header, a Wildcard pattern of the body: 500.52 (every answer of the folder for
		/// the configuration's).</item>
		/// <item>rewriteBeforeCache="true": the rules run as the handler's answer is complete, before the custom headers
		/// (X-Powered-By not there yet), compression (a dynamically compressed answer is rewritten; a static file IIS
		/// compresses statically is 500.53) and the output cache (its kept answer is served as it was kept); an answer the
		/// application flushed is not rewritten at all.</item>
		/// </list>
		/// The port's own choice, where IIS's answer is its defect: a tag cut by a flush (IIS 10 leaves it, or sends its
		/// attribute twice) is rewritten whole: what is after its '&lt;' waits for the next part.
		/// </summary>
		internal sealed class Outbound
		{
			[Flags]
			enum Tags
			{
				None = 0, A = 1, Area = 2, Base = 4, Form = 8, Frame = 16, Head = 32, IFrame = 64, Img = 128, Input = 256,
				Link = 512, Script = 1024, CustomTags = 32768,
			}

			// The reference's tags and the attributes of each (rewrite_schema.xml).
			static readonly (Tags Flag, string Tag, string[] Attributes)[] Predefined =
			{
				(Tags.A, "a", new[] { "href" }), (Tags.Area, "area", new[] { "href" }), (Tags.Base, "base", new[] { "href" }),
				(Tags.Form, "form", new[] { "action" }), (Tags.Frame, "frame", new[] { "src", "longdesc" }), (Tags.Head, "head", new[] { "profile" }),
				(Tags.IFrame, "iframe", new[] { "src", "longdesc" }), (Tags.Img, "img", new[] { "src", "longdesc", "usemap" }),
				(Tags.Input, "input", new[] { "src", "usemap" }), (Tags.Link, "link", new[] { "href" }), (Tags.Script, "script", new[] { "src" }),
			};

			sealed class OutCondition
			{
				public string Input;
				public Pattern Pattern;
				public bool Negate;
			}

			sealed class OutRule
			{
				public string Name;
				public string PreCondition;
				public Tags Filter;
				public string CustomTags;
				public List<(string Tag, string Attribute)> Custom;   // resolved
				public string ServerVariable;
				public Pattern Match;
				public bool Negate;
				public long Occurrences;
				public List<OutCondition> Conditions = new List<OutCondition>();
				public bool MatchAny;
				public bool TrackAllCaptures = true;   // the outbound rules' default (rewrite_schema.xml)
				public bool Rewrite;
				public string Value = "";
				public bool Replace = true;
				public bool StopProcessing;
				public bool OfHeader => ServerVariable != null;
				public bool OfTags => ServerVariable == null && Filter != Tags.None;
				public bool OfBody => ServerVariable == null && Filter == Tags.None;

				public bool Takes(string tag, string attribute)
				{
					foreach (var (flag, name, attributes) in Predefined)
						if ((Filter & flag) != 0 && string.Equals(tag, name, StringComparison.OrdinalIgnoreCase) && attributes.Any(a => string.Equals(a, attribute, StringComparison.OrdinalIgnoreCase)))
							return true;
					return Custom != null && Custom.Any(c => string.Equals(c.Tag, tag, StringComparison.OrdinalIgnoreCase) && string.Equals(c.Attribute, attribute, StringComparison.OrdinalIgnoreCase));
				}
			}

			sealed class PreCondition
			{
				public bool MatchAny;
				public List<OutCondition> Conditions = new List<OutCondition>();
			}

			sealed class Scope
			{
				public List<OutRule> Rules = new List<OutRule>();
				public Dictionary<string, PreCondition> PreConditions = new Dictionary<string, PreCondition>(StringComparer.OrdinalIgnoreCase);
				public Dictionary<string, List<(string Tag, string Attribute)>> CustomTags = new Dictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);
				public Dictionary<string, Map> Maps = NewMaps();
				public bool BeforeCache;
				public string Invalid;   // why IIS refuses the folder's configuration (500.52), null: it does not
			}

			readonly IisUrlRewrite host;
			// Each folder that has a rewrite section of its own (the longest first) and what is in effect there.
			readonly List<(string Base, Scope Scope)> scopes = new List<(string, Scope)>();

			/// <summary>IIS's compression (its answer is not the outbound rules' to rewrite), when the host has it.</summary>
			internal IisCompression Compression;

			/// <summary>IIS's custom headers the response will be given (IisHttpProtocol), which the rules of the body see.</summary>
			internal Func<Core.HttpContext, string, string> CustomHeader;

			Outbound(IisUrlRewrite host) { this.host = host; }

			/// <summary>The outbound rules of the application in the folder (its profile's, its web.config files'); null without any.</summary>
			internal static Outbound Load(string contentRoot)
			{
				var outbound = new Outbound(new IisUrlRewrite(contentRoot));
				var ordered = IisConfiguration.Sections(contentRoot)
					.SelectMany(s => Children(s.WebServer, "rewrite").Select(r => (s.Base, Rewrite: r, s.FileFolder, s.Server))).ToList();
				if (!ordered.Any(s => Children(s.Rewrite, "outboundRules").Any(o => o.HasElements || o.Attribute("configSource") != null))) return null;
				foreach (var folder in ordered.Select(s => s.Base).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(b => b.Length))
				{
					var scope = new Scope();
					foreach (var section in ordered.Where(s => Covers(s.Base, folder)))
					{
						foreach (var maps in Children(section.Rewrite, "rewriteMaps")) ReadMaps(outbound.host.External(maps, section.FileFolder), scope.Maps);
						foreach (var element in Children(section.Rewrite, "outboundRules"))
							outbound.Read(outbound.host.External(element, section.FileFolder), scope);
					}
					outbound.Resolve(scope);
					outbound.scopes.Add((folder, scope));
				}
				if (outbound.scopes.All(s => s.Scope.Rules.Count == 0 && s.Scope.Invalid == null)) return null;
				return outbound;
			}

			static bool TryFlag(XElement element, string name, bool otherwise, out bool value)
			{
				var text = Attribute(element, name);
				if (text == null) { value = otherwise; return true; }
				return bool.TryParse(text, out value);
			}

			void Read(XElement element, Scope scope)
			{
				var before = Attribute(element, "rewriteBeforeCache");
				if (before != null)
				{
					if (bool.TryParse(before, out var flag)) scope.BeforeCache = flag;
					else scope.Invalid ??= "rewriteBeforeCache " + before;
				}
				foreach (var item in element.Elements())
				{
					var name = Attribute(item, "name");
					switch (item.Name.LocalName)
					{
						case "clear": scope.Rules.Clear(); break;
						case "remove": scope.Rules.RemoveAll(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)); break;
						case "rule":
							if (!TryFlag(item, "enabled", true, out var enabled)) { scope.Invalid ??= "the rule " + name + ": enabled"; break; }
							if (!enabled) break;
							try { scope.Rules.Add(ReadRule(item, scope)); }
							catch (ArgumentException e) { scope.Invalid ??= "the rule " + name + ": " + e.Message; }
							break;
						case "preConditions":
							foreach (var p in item.Elements())
							{
								var pName = Attribute(p, "name");
								switch (p.Name.LocalName)
								{
									case "clear": scope.PreConditions.Clear(); break;
									case "remove": if (pName != null) scope.PreConditions.Remove(pName); break;
									case "preCondition":
										if (pName == null) { scope.Invalid ??= "a precondition without a name"; break; }
										try { scope.PreConditions[pName] = ReadPreCondition(p); }
										catch (ArgumentException e) { scope.Invalid ??= "the precondition " + pName + ": " + e.Message; }
										break;
								}
							}
							break;
						case "customTags":
							foreach (var t in item.Elements())
							{
								var tName = Attribute(t, "name");
								switch (t.Name.LocalName)
								{
									case "clear": scope.CustomTags.Clear(); break;
									case "remove": if (tName != null) scope.CustomTags.Remove(tName); break;
									case "tags":
										if (tName == null) { scope.Invalid ??= "custom tags without a name"; break; }
										var list = new List<(string, string)>();
										foreach (var tag in Children(t, "tag"))
										{
											var (tagName, attribute) = (Attribute(tag, "name"), Attribute(tag, "attribute"));
											if (string.IsNullOrEmpty(tagName) || string.IsNullOrEmpty(attribute)) { scope.Invalid ??= "a custom tag without its name or attribute"; continue; }
											list.Add((tagName, attribute));
										}
										scope.CustomTags[tName] = list;
										break;
								}
							}
							break;
					}
				}
			}

			static Syntax SyntaxOf(XElement element)
			{
				var text = Attribute(element, "patternSyntax");
				if (text == null) return Syntax.ECMAScript;
				if (!Enum.TryParse(text, true, out Syntax syntax) || int.TryParse(text, out _)) throw new ArgumentException("patternSyntax " + text);
				return syntax;
			}

			static bool Bool(XElement element, string name, bool otherwise)
			{
				if (!TryFlag(element, name, otherwise, out var value)) throw new ArgumentException(name + " " + Attribute(element, name));
				return value;
			}

			static bool Grouping(XElement element)
			{
				var text = Attribute(element, "logicalGrouping");
				if (text == null || string.Equals(text, "MatchAll", StringComparison.OrdinalIgnoreCase)) return false;
				if (string.Equals(text, "MatchAny", StringComparison.OrdinalIgnoreCase)) return true;
				throw new ArgumentException("logicalGrouping " + text);
			}

			static OutCondition ReadCondition(XElement add, Syntax syntax)
			{
				var type = Attribute(add, "matchType");
				if (type != null && !string.Equals(type, "Pattern", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("matchType " + type);
				return new OutCondition
				{
					Input = Attribute(add, "input") ?? "",
					Pattern = new Pattern(syntax, Attribute(add, "pattern") ?? "", Bool(add, "ignoreCase", true)),
					Negate = Bool(add, "negate", false),
				};
			}

			static PreCondition ReadPreCondition(XElement element)
			{
				var syntax = SyntaxOf(element);
				var pre = new PreCondition { MatchAny = Grouping(element) };
				foreach (var add in Children(element, "add")) pre.Conditions.Add(ReadCondition(add, syntax));
				return pre;
			}

			OutRule ReadRule(XElement item, Scope scope)
			{
				var name = Attribute(item, "name");
				if (string.IsNullOrEmpty(name)) throw new ArgumentException("a rule without a name");
				var syntax = SyntaxOf(item);
				var match = Children(item, "match").FirstOrDefault();
				var rule = new OutRule
				{
					Name = name,
					PreCondition = Attribute(item, "preCondition"),
					StopProcessing = Bool(item, "stopProcessing", false),
					CustomTags = Attribute(match, "customTags"),
					ServerVariable = string.IsNullOrEmpty(Attribute(match, "serverVariable")) ? null : Attribute(match, "serverVariable"),
					Negate = Bool(match, "negate", false),
				};
				foreach (var flag in (Attribute(match, "filterByTags") ?? "None").Split(',').Select(f => f.Trim()).Where(f => f.Length > 0))
				{
					if (!Enum.TryParse(flag, true, out Tags tags) || int.TryParse(flag, out _)) throw new ArgumentException("filterByTags " + flag);
					rule.Filter |= tags;
				}
				if (rule.OfHeader) rule.Filter = Tags.None;
				var occurrences = Attribute(match, "occurrences");
				if (occurrences != null && !long.TryParse(occurrences, NumberStyles.Integer, CultureInfo.InvariantCulture, out rule.Occurrences)) throw new ArgumentException("occurrences " + occurrences);
				// IIS 10: occurrences of a rule of tags or of a header, a Wildcard pattern of the body: 500.52.
				if (rule.Occurrences != 0 && !rule.OfBody) throw new ArgumentException("occurrences of a rule that is not the body's");
				if (syntax == Syntax.Wildcard && rule.OfBody) throw new ArgumentException("a Wildcard pattern without a tag filter");
				rule.Match = new Pattern(syntax, Attribute(match, "pattern") ?? "", Bool(match, "ignoreCase", true));
				var conditions = Children(item, "conditions").FirstOrDefault();
				if (conditions != null)
				{
					rule.MatchAny = Grouping(conditions);
					rule.TrackAllCaptures = Bool(conditions, "trackAllCaptures", true);
					foreach (var add in Children(conditions, "add")) rule.Conditions.Add(ReadCondition(add, syntax));
				}
				var action = Children(item, "action").FirstOrDefault();
				var type = Attribute(action, "type") ?? "None";
				if (string.Equals(type, "Rewrite", StringComparison.OrdinalIgnoreCase)) rule.Rewrite = true;
				else if (!string.Equals(type, "None", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("action " + type);
				rule.Value = Attribute(action, "value") ?? "";
				rule.Replace = Bool(action, "replace", true);
				return rule;
			}

			// What a rule names is there (IIS 10: a precondition, custom tags that are not: every answer 500.52).
			void Resolve(Scope scope)
			{
				foreach (var rule in scope.Rules)
				{
					if (rule.PreCondition != null && rule.PreCondition.Length > 0 && !scope.PreConditions.ContainsKey(rule.PreCondition))
						scope.Invalid ??= "the rule " + rule.Name + ": its precondition " + rule.PreCondition + " is not there";
					if ((rule.Filter & Tags.CustomTags) != 0)
					{
						if (string.IsNullOrEmpty(rule.CustomTags) || !scope.CustomTags.TryGetValue(rule.CustomTags, out var tags))
							scope.Invalid ??= "the rule " + rule.Name + ": its custom tags " + rule.CustomTags + " are not there";
						else rule.Custom = tags;
					}
				}
			}

			Scope For(string path)
			{
				foreach (var (folder, scope) in scopes)
					if (Covers(folder, path)) return scope;
				return null;
			}

			static string PathOf(Core.HttpContext context)
			{
				var path = (context.Request.PathBase.Value ?? "") + (context.Request.Path.Value ?? "");
				return path.Length == 0 ? "/" : path;
			}

			State NewState(Core.HttpContext context, Scope scope)
			{
				var request = context.Request;
				return new State
				{
					Context = context,
					Path = PathOf(context),
					Query = request.QueryString.HasValue ? request.QueryString.Value.Substring(1) : "",
					RawTarget = AspNetCoreWorkerRequest.RawTarget(context),
					// (the URL the handler served: IIS 10's {REQUEST_URI} of a rewritten request is the rewritten URL)
					Rewritten = true,
					Variables = context.Features.Get<IisServerVariables>()?.Values,
					Maps = scope.Maps,
					Outbound = true,
					CustomHeader = scope.BeforeCache ? null : CustomHeader,
				};
			}

			bool Passes(PreCondition pre, State state)
			{
				foreach (var condition in pre.Conditions)
				{
					var matched = condition.Pattern.Match(host.Expand(condition.Input, NoCaptures, NoCaptures, state)) != null;
					if (condition.Negate) matched = !matched;
					if (pre.MatchAny && matched) return true;
					if (!pre.MatchAny && !matched) return false;
				}
				return !pre.MatchAny || pre.Conditions.Count == 0;
			}

			bool Passes(OutRule rule, Scope scope, State state) =>
				string.IsNullOrEmpty(rule.PreCondition) || Passes(scope.PreConditions[rule.PreCondition], state);

			// The conditions' captures when they hold (null: they do not). Tracked (the default): each condition's groups after the
			// ones before, while every condition before matched (IIS 10, MatchAny: a second condition's are not there).
			string[] Conditions(OutRule rule, string[] r, State state)
			{
				var last = NoCaptures;
				List<string> all = rule.TrackAllCaptures ? new List<string>() : null;
				var prefix = true;
				foreach (var condition in rule.Conditions)
				{
					var value = host.Expand(condition.Input, r, all != null ? all.ToArray() : last, state);
					var captures = condition.Pattern.Match(value);
					var matched = captures != null;
					if (condition.Negate) { matched = !matched; captures = null; }
					if (matched && captures != null)
					{
						if (all != null) { if (prefix) all.AddRange(all.Count == 0 ? captures : captures.Skip(1)); }
						else last = captures;
					}
					if (!matched) prefix = false;
					if (rule.MatchAny && matched) return all != null ? all.ToArray() : last;
					if (!rule.MatchAny && !matched) return null;
				}
				if (rule.MatchAny && rule.Conditions.Count > 0) return null;
				return all != null ? all.ToArray() : last;
			}

			// The rule's value for its input when it matches (null: it does not, or its action is None).
			string Apply(OutRule rule, string input, State state, out bool matched)
			{
				matched = false;
				var r = rule.Match.Match(input);
				if (rule.Negate) r = r == null ? NoCaptures : null;
				if (r == null) return null;
				var c = Conditions(rule, r, state);
				if (c == null) return null;
				matched = true;
				return rule.Rewrite ? host.Expand(rule.Value, r, c, state) : null;
			}

			// ---- the response's headers

			/// <summary>The header rules run on the response's headers (false: a reference beyond the groups, IIS's 500.52).</summary>
			bool RewriteHeaders(Core.HttpContext context, Scope scope, bool dryRun)
			{
				var state = NewState(context, scope);
				// (IIS's error page: the rules and their preconditions see the answer before it, without its type and Cache-Control)
				state.ErrorPage = !dryRun && context.Features.Get<IisErrorFlags>()?.DetailedPage == true;
				var headers = context.Response.Headers;
				foreach (var rule in scope.Rules)
				{
					if (!rule.OfHeader || !Passes(rule, scope, state)) continue;
					if (!rule.ServerVariable.StartsWith("RESPONSE_", StringComparison.OrdinalIgnoreCase)) continue;
					var name = rule.ServerVariable.Substring(9).Replace('_', '-');
					// IIS's error page: its type and Cache-Control are set after the rules (IIS 10: a rule of either leaves its 404's)
					if (state.ErrorPage && IsErrorPageHeader(name)) continue;
					var values = headers.TryGetValue(name, out var present) && present.Count > 0 ? present.ToArray() : new[] { "" };
					var result = new List<string>();
					var any = false;
					foreach (var value in values)
					{
						var rewritten = Apply(rule, value ?? "", state, out var matched);
						if (state.BadReference) return false;
						if (rewritten == null) { if (present.Count > 0) result.Add(value); continue; }
						any = true;
						if (rule.Replace) result.Add(rewritten);
						else
						{
							if (present.Count > 0) result.Add(value);
							result.Add(rewritten);
						}
					}
					if (!dryRun && any) headers[name] = result.ToArray();
					if (any && rule.StopProcessing) break;
				}
				return true;
			}

			internal static bool IsErrorPageHeader(string name) =>
				string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "Cache-Control", StringComparison.OrdinalIgnoreCase);

			// ---- the body

			/// <summary>The body's text: its bytes as UTF-8, a byte that is none as Latin-1; each character's first byte.</summary>
			sealed class Text
			{
				public readonly byte[] Bytes;
				public readonly string Value;
				readonly int[] starts;

				public Text(byte[] bytes, int length)
				{
					Bytes = bytes;
					var chars = new StringBuilder(length);
					var list = new List<int>(length + 1);
					for (var i = 0; i < length;)
					{
						var b = bytes[i];
						int count = b < 0x80 ? 1 : b >= 0xC2 && b <= 0xDF ? 2 : b >= 0xE0 && b <= 0xEF ? 3 : b >= 0xF0 && b <= 0xF4 ? 4 : 0;
						var valid = count > 0 && i + count <= length;
						for (var k = 1; valid && k < count; k++) valid = (bytes[i + k] & 0xC0) == 0x80;
						if (valid && count > 1)
						{
							var text = Encoding.UTF8.GetString(bytes, i, count);
							valid = text.Length > 0 && text.IndexOf('�') < 0;
							if (valid)
							{
								foreach (var ch in text) { chars.Append(ch); list.Add(i); }
								i += count;
								continue;
							}
						}
						chars.Append((char)b);
						list.Add(i);
						i++;
					}
					list.Add(length);
					Value = chars.ToString();
					starts = list.ToArray();
				}

				public int ByteOf(int index) => starts[index];
			}

			/// <summary>The text with its replacements (character ranges, in order): the bytes between them as they were.</summary>
			static byte[] Replace(Text text, List<(int Start, int End, string Value)> replacements)
			{
				if (replacements.Count == 0) return null;
				var output = new MemoryStream(text.Bytes.Length + 64);
				var at = 0;
				foreach (var (start, end, value) in replacements)
				{
					var from = text.ByteOf(start);
					output.Write(text.Bytes, at, from - at);
					var bytes = Encoding.UTF8.GetBytes(value);
					output.Write(bytes, 0, bytes.Length);
					at = text.ByteOf(end);
				}
				output.Write(text.Bytes, at, text.ByteOf(text.Value.Length) - at);
				return output.ToArray();
			}

			/// <summary>Where the part's markup is cut (a tag or a comment not ended): what comes from there waits for the next part.</summary>
			static int Unfinished(byte[] bytes, int length)
			{
				var text = Encoding.Latin1.GetString(bytes, 0, length);
				for (var i = 0; i < text.Length; i++)
				{
					if (string.CompareOrdinal(text, i, "<!--", 0, 4) == 0)
					{
						var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
						if (end < 0) return i;
						i = end + 2;
						continue;
					}
					if (text[i] == '<' && (i + 1 >= text.Length || char.IsAsciiLetter(text[i + 1])))
					{
						var end = Scan(text, i, null);
						if (end < 0) return i;
						i = end - 1;
					}
				}
				return -1;
			}

			/// <summary>
			/// A tag from its '&lt;': each attribute with a value given to the visitor (its name, the value's range), the position
			/// after its '&gt;' (-1: the text ends first).
			/// </summary>
			static int Scan(string text, int start, Action<string, string, int, int> visit)
			{
				var i = start + 1;
				var nameStart = i;
				while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '>' && text[i] != '/' && text[i] != '=') i++;
				var tag = text.Substring(nameStart, i - nameStart);
				while (true)
				{
					while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == '/')) i++;
					if (i >= text.Length) return -1;
					if (text[i] == '>') return i + 1;
					var attributeStart = i;
					while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '>' && text[i] != '=' && !(text[i] == '/' && i + 1 < text.Length && text[i + 1] == '>')) i++;
					var attribute = text.Substring(attributeStart, i - attributeStart);
					if (attribute.Length == 0 && i < text.Length && text[i] == '=') { i++; continue; }
					var j = i;
					while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
					if (j >= text.Length) return -1;
					if (text[j] != '=') { i = j; continue; }
					j++;
					while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
					if (j >= text.Length) return -1;
					int valueStart, valueEnd;
					if (text[j] == '"' || text[j] == '\'')
					{
						var close = text.IndexOf(text[j], j + 1);
						if (close < 0) return -1;
						valueStart = j + 1;
						valueEnd = close;
						i = close + 1;
					}
					else
					{
						valueStart = j;
						while (j < text.Length && !char.IsWhiteSpace(text[j]) && text[j] != '>') j++;
						if (j >= text.Length) return -1;
						valueEnd = j;
						i = j;
					}
					visit?.Invoke(tag, attribute, valueStart, valueEnd);
				}
			}

			/// <summary>One pass over the body: a rule of the body's, or the chain of rules of tags that come one after another.</summary>
			byte[] Pass(byte[] bytes, int length, List<OutRule> rules, State state, long[] left, int index)
			{
				var text = new Text(bytes, length);
				var replacements = new List<(int, int, string)>();
				if (rules[0].OfBody)
				{
					var rule = rules[0];
					var input = text.Value;
					foreach (var m in Matches(rule, input))
					{
						if (rule.Occurrences > 0 && left[index] <= 0) break;
						var c = Conditions(rule, m.Captures, state);
						if (c == null) continue;
						if (rule.Occurrences > 0) left[index]--;
						if (!rule.Rewrite) continue;
						var value = host.Expand(rule.Value, m.Captures, c, state);
						if (state.BadReference) return null;
						replacements.Add((m.Start, m.End, value));
					}
				}
				else
				{
					var value = text.Value;
					for (var i = 0; i < value.Length; i++)
					{
						if (string.CompareOrdinal(value, i, "<!--", 0, 4) == 0)
						{
							var end = value.IndexOf("-->", i + 4, StringComparison.Ordinal);
							if (end < 0) break;
							i = end + 2;
							continue;
						}
						if (value[i] != '<' || i + 1 >= value.Length || !char.IsAsciiLetter(value[i + 1])) continue;
						var after = Scan(value, i, (tag, attribute, start, end) =>
						{
							if (state.BadReference) return;
							var current = value.Substring(start, end - start);
							var changed = false;
							foreach (var rule in rules)
							{
								if (!rule.Takes(tag, attribute)) continue;
								var rewritten = Apply(rule, current, state, out _);
								if (state.BadReference) return;
								if (rewritten == null) continue;
								current = rewritten;
								changed = true;
								if (rule.StopProcessing) break;
							}
							if (changed) replacements.Add((start, end, current));
						});
						if (state.BadReference) return null;
						if (after < 0) break;
						i = after - 1;
					}
				}
				return Replace(text, replacements) ?? bytes[..length];
			}

			static IEnumerable<(int Start, int End, string[] Captures)> Matches(OutRule rule, string input)
			{
				if (rule.Negate)
				{
					// (a body without the pattern: the rule's action once, on nothing)
					if (rule.Match.Match(input) == null) yield return (0, 0, NoCaptures);
					yield break;
				}
				var at = 0;
				while (at <= input.Length)
				{
					var found = rule.Match.MatchAt(input, at);
					if (found == null) yield break;
					var (start, length, captures) = found.Value;
					yield return (start, start + length, captures);
					at = length == 0 ? start + 1 : start + length;
				}
			}

			/// <summary>The body's rules on a part of it (null: a reference beyond the groups, 500.52).</summary>
			byte[] RewriteBody(byte[] bytes, int length, Scope scope, List<OutRule> rules, State state, long[] left)
			{
				var current = bytes[..length];
				for (var i = 0; i < rules.Count;)
				{
					var group = new List<OutRule> { rules[i] };
					if (rules[i].OfTags)
						while (i + group.Count < rules.Count && rules[i + group.Count].OfTags) group.Add(rules[i + group.Count]);
					current = Pass(current, current.Length, group, state, left, i);
					if (current == null) return null;
					// A rule of the body's stopProcessing: the rules after it are not run, whether it matched or not (IIS 10).
					if (group[0].OfBody && group[0].StopProcessing) break;
					i += group.Count;
				}
				return current;
			}

			// ---- the middlewares

			/// <summary>
			/// In front of IIS's custom headers (their OnStarting runs before this one's, which is registered first): the header
			/// rules on the answer as it is sent, whatever answered it.
			/// </summary>
			internal sealed class HeadersMiddleware
			{
				readonly Core.RequestDelegate next;
				readonly Outbound outbound;

				public HeadersMiddleware(Core.RequestDelegate next, Outbound outbound)
				{
					this.next = next;
					this.outbound = outbound;
				}

				public Task Invoke(Core.HttpContext context)
				{
					context.Response.OnStarting(static state =>
					{
						var (outbound, context) = ((Outbound, Core.HttpContext))state;
						if (context.Features.Get<IisOutboundRefused>() != null || context.Features.Get<HeadersDone>() != null) return Task.CompletedTask;
						var scope = outbound.For(PathOf(context));
						if (scope == null || scope.Invalid != null || scope.BeforeCache || !scope.Rules.Any(r => r.OfHeader)) return Task.CompletedTask;
						outbound.RewriteHeaders(context, scope, dryRun: false);
						return Task.CompletedTask;
					}, (outbound, context));
					return next(context);
				}
			}

			/// <summary>The headers' rules are run already, or are not to be (rewriteBeforeCache).</summary>
			sealed class HeadersDone { }

			/// <summary>Inside IIS's error pages (theirs are not rewritten), outside the handlers and the output cache: the body's rules.</summary>
			internal sealed class BodyMiddleware
			{
				readonly Core.RequestDelegate next;
				readonly Outbound outbound;

				public BodyMiddleware(Core.RequestDelegate next, Outbound outbound)
				{
					this.next = next;
					this.outbound = outbound;
				}

				public async Task Invoke(Core.HttpContext context)
				{
					var inner = context.Features.Get<Core.Features.IHttpResponseBodyFeature>();
					var body = new Body(outbound, context, inner);
					context.Features.Set<Core.Features.IHttpResponseBodyFeature>(body);
					try
					{
						await next(context);
						await body.FlushWriterAsync();
					}
					finally
					{
						context.Features.Set(inner);
					}
					await body.FinishAsync();
					if (body.CompletePending) await inner.CompleteAsync();
				}
			}

			enum Mode { Undecided, Through, Rewriting, Whole }

			/// <summary>The response's body: as it is, rewritten part by part as it is flushed, or whole (rewriteBeforeCache).</summary>
			sealed class Body : Stream, Core.Features.IHttpResponseBodyFeature
			{
				readonly Outbound outbound;
				readonly Core.HttpContext context;
				readonly Core.Features.IHttpResponseBodyFeature inner;
				PipeWriter writer;
				Mode mode;
				Scope scope;
				List<OutRule> rules;
				State state;
				long[] left;
				MemoryStream buffer;
				byte[] pending = Array.Empty<byte>();   // a tag cut by a flush, for the next part
				ChunkedBody chunks;
				bool flushed;
				internal bool CompletePending;

				public Body(Outbound outbound, Core.HttpContext context, Core.Features.IHttpResponseBodyFeature inner)
				{
					this.outbound = outbound;
					this.context = context;
					this.inner = inner;
				}

				void Decide()
				{
					if (mode != Mode.Undecided) return;
					mode = Mode.Through;
					scope = outbound.For(PathOf(context));
					if (scope == null || scope.Rules.Count == 0 && scope.Invalid == null) return;
					if (scope.Invalid != null) { Refuse(52); return; }
					state = outbound.NewState(context, scope);
					if (scope.BeforeCache)
					{
						context.Features.Set(new HeadersDone());
						// (the output cache's kept answer: rewritten as it was kept)
						if (context.Features.Get<IisDecision>()?.Module == "HttpCacheModule") return;
					}
					else if (!outbound.RewriteHeaders(context, scope, dryRun: true)) { Refuse(52); return; }
					rules = scope.Rules.Where(r => !r.OfHeader && outbound.Passes(r, scope, state)).ToList();
					if (scope.BeforeCache)
					{
						if (rules.Count > 0 && outbound.Compression?.Predict(context) is { Static: true }) { Refuse(53); return; }
						mode = Mode.Whole;
					}
					else
					{
						if (rules.Count == 0) return;
						if (outbound.Compression?.Predict(context) != null) { Refuse(52); return; }
						mode = Mode.Rewriting;
					}
					left = rules.Select(r => r.Occurrences).ToArray();
					buffer = new MemoryStream();
					// (System.Web's own chunks of a flushed page read back: what is sent is chunked by Kestrel)
					chunks = ChunkedBody.Take(context);
				}

				// URL Rewrite's own error: 500.52 (IIS's page for it: IisHttpErrors), the answer's headers and body dropped.
				void Refuse(int subStatus)
				{
					mode = Mode.Through;
					var response = context.Response;
					if (response.HasStarted) return;
					response.Headers.Clear();
					response.StatusCode = 500;
					var feature = context.Features.Get<Core.Features.IHttpResponseFeature>();
					if (feature != null) feature.ReasonPhrase = "URL Rewrite Module Error.";
					IisLogStatus.Set(context, subStatus);
					IisDecision.Set(context, IisDecision.Rewrite);
					// (500.53, rewriteBeforeCache's: IIS 10 sends its custom headers with it)
					if (subStatus == 52) context.Features.Set(new IisOutboundRefused());
					refused = true;
				}

				bool refused;

				internal Task FlushWriterAsync() => writer == null ? Task.CompletedTask : writer.FlushAsync().AsTask();

				/// <summary>The end: the rest rewritten (the whole answer when it was not flushed, its length), or nothing.</summary>
				internal async Task FinishAsync()
				{
					if (mode == Mode.Undecided) Decide();
					if (refused || mode == Mode.Through) return;
					var response = context.Response;
					if (mode == Mode.Whole)
					{
						if (!outbound.RewriteHeaders(context, scope, dryRun: false)) { Refuse(52); return; }
						var whole = outbound.RewriteBody(buffer.GetBuffer(), (int)buffer.Length, scope, rules, state, left);
						if (whole == null) { Refuse(52); return; }
						response.ContentLength = whole.Length;
						if (!Core.HttpMethods.IsHead(context.Request.Method)) await inner.Stream.WriteAsync(whole, 0, whole.Length);
						return;
					}
					// (a range's answer has not the whole file's IisStaticResponse: the file of the URL)
					var file = context.Features.Get<IisStaticResponse>()?.PhysicalPath;
					if (file == null && response.StatusCode == 206 && response.Headers.ContainsKey("Content-Range")) file = outbound.host.Physical(PathOf(context));
					if (!flushed && file != null && File.Exists(file) && (response.StatusCode == 206 || Core.HttpMethods.IsHead(context.Request.Method)))
					{
						// A static file's range, its HEAD: the whole file rewritten, then what was asked for of it.
						byte[] content;
						try { content = File.ReadAllBytes(file); }
						catch (IOException) { content = Array.Empty<byte>(); }
						var rewritten = outbound.RewriteBody(content, content.Length, scope, rules, state, left);
						if (rewritten == null) { Refuse(52); return; }
						if (Core.HttpMethods.IsHead(context.Request.Method)) { response.ContentLength = rewritten.Length; return; }
						var range = Regex.Match(response.Headers.ContentRange.ToString(), @"^bytes (\d+)-(\d+)/");
						if (range.Success)
						{
							var from = (int)Math.Min(long.Parse(range.Groups[1].Value, CultureInfo.InvariantCulture), rewritten.Length);
							var to = (int)Math.Min(long.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture), rewritten.Length - 1);
							// (a range asked for from its end: as many of the last bytes)
							var suffix = Regex.Match(context.Request.Headers.Range.ToString(), @"^\s*bytes\s*=\s*-(\d+)\s*$");
							if (suffix.Success)
							{
								var count = (int)Math.Min(long.Parse(suffix.Groups[1].Value, CultureInfo.InvariantCulture), rewritten.Length);
								from = rewritten.Length - count;
								to = rewritten.Length - 1;
							}
							else if (Regex.IsMatch(context.Request.Headers.Range.ToString(), @"^\s*bytes\s*=\s*\d+-\s*$")) to = rewritten.Length - 1;
							var part = to >= from ? rewritten[from..(to + 1)] : Array.Empty<byte>();
							response.Headers.ContentRange = "bytes " + from + "-" + to + "/" + rewritten.Length;
							response.ContentLength = part.Length;
							await inner.Stream.WriteAsync(part, 0, part.Length);
							return;
						}
					}
					var rest = Combine(pending, buffer);
					pending = Array.Empty<byte>();
					var output = outbound.RewriteBody(rest, rest.Length, scope, rules, state, left);
					if (output == null) { if (!flushed) Refuse(52); return; }
					if (!flushed)
					{
						if (Core.HttpMethods.IsHead(context.Request.Method)) return;
						response.ContentLength = output.Length;
					}
					if (output.Length > 0 && !Core.HttpMethods.IsHead(context.Request.Method)) await inner.Stream.WriteAsync(output, 0, output.Length);
				}

				static byte[] Combine(byte[] first, MemoryStream second)
				{
					var all = new byte[first.Length + second.Length];
					first.CopyTo(all, 0);
					Array.Copy(second.GetBuffer(), 0, all, first.Length, second.Length);
					return all;
				}

				// Flushed by the application: what is there rewritten and sent (chunked), but a tag it cuts; rewriteBeforeCache:
				// the answer is not rewritten at all (IIS 10).
				async Task FlushPartAsync(CancellationToken cancellationToken)
				{
					if (mode == Mode.Whole)
					{
						mode = Mode.Through;
						if (buffer.Length > 0) await inner.Stream.WriteAsync(buffer.GetBuffer(), 0, (int)buffer.Length, cancellationToken);
						buffer = null;
						return;
					}
					var all = Combine(pending, buffer);
					buffer.SetLength(0);
					var cut = rules.Any(r => r.OfTags) ? Unfinished(all, all.Length) : -1;
					var length = cut < 0 ? all.Length : cut;
					pending = all[length..];
					if (!flushed)
					{
						flushed = true;
						context.Response.ContentLength = null;
					}
					var output = outbound.RewriteBody(all, length, scope, rules, state, left);
					if (output == null) { mode = Mode.Through; output = all; pending = Array.Empty<byte>(); }
					if (output.Length > 0) await inner.Stream.WriteAsync(output, 0, output.Length, cancellationToken);
				}

				public Stream Stream => this;
				public PipeWriter Writer => writer ??= PipeWriter.Create(this, new StreamPipeWriterOptions(leaveOpen: true));
				public void DisableBuffering() => inner.DisableBuffering();
				public Task StartAsync(CancellationToken cancellationToken = default)
				{
					Decide();
					return mode == Mode.Through ? inner.StartAsync(cancellationToken) : Task.CompletedTask;
				}
				public async Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default)
				{
					Decide();
					if (mode == Mode.Through) { if (!refused) await inner.SendFileAsync(path, offset, count, cancellationToken); return; }
					using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, true);
					file.Seek(offset, SeekOrigin.Begin);
					if (count == null) await file.CopyToAsync(buffer, cancellationToken);
					else
					{
						var chunk = new byte[64 * 1024];
						for (var remaining = count.Value; remaining > 0;)
						{
							var read = await file.ReadAsync(chunk, 0, (int)Math.Min(chunk.Length, remaining), cancellationToken);
							if (read == 0) break;
							await buffer.WriteAsync(chunk, 0, read, cancellationToken);
							remaining -= read;
						}
					}
				}
				public Task CompleteAsync()
				{
					if (mode == Mode.Through && !refused) return inner.CompleteAsync();
					CompletePending = true;   // the middleware ends it
					return Task.CompletedTask;
				}

				public override bool CanRead => false;
				public override bool CanSeek => false;
				public override bool CanWrite => true;
				public override long Length => throw new NotSupportedException();
				public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
				public override int Read(byte[] data, int offset, int count) => throw new NotSupportedException();
				public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
				public override void SetLength(long value) => throw new NotSupportedException();
				public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
				public override async Task FlushAsync(CancellationToken cancellationToken)
				{
					if (mode == Mode.Undecided) return;   // nothing written yet: nothing to send
					if (refused) return;
					if (mode != Mode.Through) await FlushPartAsync(cancellationToken);
					if (mode == Mode.Through || flushed) await inner.Stream.FlushAsync(cancellationToken);
				}
				// System.Web's chunks read back (chunks), the rest as it is.
				ReadOnlyMemory<byte> Data(ReadOnlyMemory<byte> data)
				{
					if (chunks == null) return data;
					var decoded = new MemoryStream();
					chunks.Decode(data.Span, decoded);
					return new ReadOnlyMemory<byte>(decoded.GetBuffer(), 0, (int)decoded.Length);
				}
				public override void Write(byte[] data, int offset, int count) =>
					WriteAsync(new ReadOnlyMemory<byte>(data, offset, count)).AsTask().GetAwaiter().GetResult();
				public override Task WriteAsync(byte[] data, int offset, int count, CancellationToken cancellationToken) =>
					WriteAsync(new ReadOnlyMemory<byte>(data, offset, count), cancellationToken).AsTask();
				public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
				{
					if (data.Length == 0) return default;
					Decide();
					if (refused) return default;
					if (mode == Mode.Through) return chunks == null ? inner.Stream.WriteAsync(data, cancellationToken) : inner.Stream.WriteAsync(Data(data), cancellationToken);
					if (chunks != null) chunks.Decode(data.Span, buffer);
					else buffer.Write(data.Span);
					return default;
				}
			}
		}
	}
}

#endif
