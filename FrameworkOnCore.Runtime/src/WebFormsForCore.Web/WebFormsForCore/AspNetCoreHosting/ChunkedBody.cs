#if NETCOREAPP

using System.IO;
using Core = Microsoft.AspNetCore.Http;

namespace System.Web.Hosting
{
	/// <summary>
	/// The chunks System.Web writes itself (HttpResponse: a page flushed over HTTP/1.1, "Transfer-Encoding: chunked" its
	/// header, each part its size before it; Kestrel sends them as they are) read back into the body's bytes, for a step
	/// that changes the body (IisCompression, URL Rewrite's outbound rules): the header taken away, Kestrel chunks what the
	/// step sends. The size lines' extensions and the trailer are dropped.
	/// </summary>
	internal sealed class ChunkedBody
	{
		enum State { Size, SizeEnd, Data, DataEnd, Trailer, Done }

		State state;
		long size;
		bool extension;
		int trailerLine;   // the trailer line's length so far (an empty one ends it)

		/// <summary>When the answer's header says System.Web chunked it: the header taken away, the decoder for its body; else null.</summary>
		internal static ChunkedBody Take(Core.HttpContext context)
		{
			if (!IsChunked(context)) return null;
			context.Response.Headers.Remove("Transfer-Encoding");
			return new ChunkedBody();
		}

		/// <summary>The answer's header says System.Web chunked it (the header left: IisOutputCache's copy of what is sent).</summary>
		internal static bool IsChunked(Core.HttpContext context) =>
			context.Response.Headers.TryGetValue("Transfer-Encoding", out var value) && string.Equals(value.ToString().Trim(), "chunked", StringComparison.OrdinalIgnoreCase);

		/// <summary>The data of the chunks in the bytes written to the output (what is cut stays for the next ones).</summary>
		internal void Decode(ReadOnlySpan<byte> input, Stream output)
		{
			var i = 0;
			while (i < input.Length)
			{
				var b = input[i];
				switch (state)
				{
					case State.Size:
						if (b == '\r') { state = State.SizeEnd; i++; break; }
						if (b == ';') extension = true;
						else if (!extension)
						{
							var digit = b >= '0' && b <= '9' ? b - '0' : b >= 'a' && b <= 'f' ? b - 'a' + 10 : b >= 'A' && b <= 'F' ? b - 'A' + 10 : -1;
							if (digit >= 0) size = size * 16 + digit;
						}
						i++;
						break;
					case State.SizeEnd:
						i++;   // '\n'
						extension = false;
						state = size == 0 ? State.Trailer : State.Data;
						trailerLine = 0;
						break;
					case State.Data:
						var count = (int)Math.Min(size, input.Length - i);
						output.Write(input.Slice(i, count));
						i += count;
						size -= count;
						if (size == 0) state = State.DataEnd;
						break;
					case State.DataEnd:
						if (b == '\n') state = State.Size;
						i++;
						break;
					case State.Trailer:
						if (b == '\n')
						{
							if (trailerLine == 0) state = State.Done;
							trailerLine = 0;
						}
						else if (b != '\r') trailerLine++;
						i++;
						break;
					case State.Done:
						return;
				}
			}
		}
	}
}

#endif
