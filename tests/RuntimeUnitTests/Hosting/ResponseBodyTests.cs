using System.IO.Compression;
using System.Text;
using System.Web.Hosting;
using Microsoft.AspNetCore.Http;

namespace FrameworkOnCore.Runtime.Tests.Hosting;

/// <summary>
/// The steps that hold or copy the response's body (IisCompression, IisOutputCache; ResponseBodyWrapper) with what
/// System.Web writes: its own chunks of a flushed page (ChunkedBody), the body's writer, a file sent.
/// </summary>
public class ResponseBodyTests
{
    const string Dynamic = "<profile><globalModules><add name='DynamicCompressionModule' /></globalModules><system.webServer /></profile>";

    /// <summary>The text in HTTP/1.1's chunks as System.Web's HttpResponse writes them (a size line's extension in the first).</summary>
    static byte[] Chunked(params string[] parts)
    {
        var text = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
            text.Append(Encoding.UTF8.GetByteCount(parts[i]).ToString("x")).Append(i == 0 ? ";name=x" : "").Append("\r\n").Append(parts[i]).Append("\r\n");
        text.Append("0\r\nX-Trailer: t\r\n\r\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    static string Gunzip(byte[] raw)
    {
        using var input = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    [Fact] // the chunks read back whatever the writes cut them at (a size line, the data, the CRLF, the trailer)
    public void Chunks_cut_anywhere_are_read_back()
    {
        var chunked = Chunked("Hello, ", "chunked ", "world");
        for (var cut = 1; cut < chunked.Length; cut++)
        {
            var decoder = new DefaultHttpContext();
            decoder.Response.Headers["Transfer-Encoding"] = "chunked";
            var chunks = ChunkedBody.Take(decoder);
            Assert.False(decoder.Response.Headers.ContainsKey("Transfer-Encoding"));
            var output = new MemoryStream();
            chunks.Decode(chunked.AsSpan(0, cut), output);
            chunks.Decode(chunked.AsSpan(cut), output);
            chunks.Decode(Encoding.ASCII.GetBytes("after the end"), output);
            Assert.Equal("Hello, chunked world", Encoding.UTF8.GetString(output.ToArray()));
        }
        Assert.Null(ChunkedBody.Take(new DefaultHttpContext()));
    }

    [Fact] // System.Web's chunks of a page compressed: read back, the whole answer compressed (its length), Kestrel's own chunks after a flush
    public async Task A_chunked_page_is_compressed_without_its_chunks()
    {
        using var site = new Site(profile: Dynamic);
        var compression = new IisCompression(site.Root);
        foreach (var flush in new[] { false, true })
        {
            var context = Site.Request("/page.aspx");
            context.Request.Headers.AcceptEncoding = "gzip";
            var chunked = Chunked("first ", "second ", "third");
            await new IisCompression.Middleware(async c =>
            {
                c.Response.ContentType = "text/html";
                c.Response.Headers["Transfer-Encoding"] = "chunked";
                await c.Response.Body.WriteAsync(chunked.AsMemory(0, 12));
                if (flush) await c.Response.Body.FlushAsync();
                c.Response.Body.Write(chunked, 12, 10);
                await c.Response.Body.WriteAsync(chunked, 22, chunked.Length - 22);
            }, compression).Invoke(context);
            Assert.False(context.Response.Headers.ContainsKey("Transfer-Encoding"));
            Assert.Equal("gzip", context.Response.Headers.ContentEncoding.ToString());
            var raw = ((MemoryStream)context.Response.Body).ToArray();
            Assert.Equal(flush ? null : raw.Length, context.Response.ContentLength);
            Assert.Equal("first second third", Gunzip(raw));
        }
    }

    [Fact] // IIS's output cache: the handler's answer kept once frequent (written, through the body's writer, a file sent), then answered from it
    public async Task The_output_cache_keeps_what_was_written()
    {
        using var site = new Site(Site.WebServer("<caching><profiles><add extension='.aspx' policy='CacheUntilChange' /></profiles></caching>" +
            "<serverRuntime frequentHitTimePeriod='01:00:00' />"));   // (an hour: the suite's load may part the two first requests by 10 s)
        var file = Path.Combine(site.Root, "f.txt");
        File.WriteAllText(file, "0123456789");
        var cache = IisOutputCache.Load(site.Root);
        var ran = 0;
        async Task<DefaultHttpContext> Get()
        {
            var context = Site.Request("/page.aspx");
            context.Response.Body = new MemoryStream();
            var answered = await cache.RunAsync(context, async () =>
            {
                ran++;
                context.Response.ContentType = "text/plain";
                await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("body "));
                context.Response.Body.Write(Encoding.UTF8.GetBytes("sync "));
                await context.Response.BodyWriter.WriteAsync(Encoding.UTF8.GetBytes("piped "));
                await context.Response.SendFileAsync(file, 2, 3);
                await context.Response.SendFileAsync(file, 8, null);
            });
            Assert.True(answered);
            return context;
        }
        for (var i = 0; i < 3; i++)
        {
            var context = await Get();
            Assert.Equal("body sync piped 23489", Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()));
            Assert.Equal(i < 2 ? null : 21, context.Response.ContentLength);
        }
        Assert.Equal(2, ran);
    }
}
