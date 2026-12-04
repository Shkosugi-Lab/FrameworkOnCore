#if NETCOREAPP

using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Core = Microsoft.AspNetCore.Http;

namespace System.Web.Hosting
{
	/// <summary>
	/// The response's body feature a step of IIS's puts in front of the application's answer (IisCompression, IisHttpErrors,
	/// URL Rewrite's outbound rules, IisOutputCache): what they share, each saying only what it decides and what it does to
	/// the body.
	/// <list type="bullet">
	/// <item>The feature, not Response.Body, is replaced: ASP.NET Core's stream feature would flush the answer as it
	/// completes, the steps before it taking that for the application's flush (chunked, without its Content-Length).</item>
	/// <item>Its stream and its PipeWriter are one: what is written through either reaches the step, and the writer's
	/// bytes are flushed into it before the step ends the answer.</item>
	/// <item>A step that holds the answer defers the application's CompleteAsync (CompletePending): the answer is ended
	/// once the step has sent what it held (FinishAsync).</item>
	/// <item>System.Web's own chunks of a flushed page (ChunkedBody) read back when the step changes the body: Kestrel
	/// chunks what the step sends.</item>
	/// </list>
	/// </summary>
	internal abstract class ResponseBodyWrapper : Stream, Core.Features.IHttpResponseBodyFeature
	{
		protected readonly Core.HttpContext Context;
		protected readonly Core.Features.IHttpResponseBodyFeature Inner;
		PipeWriter writer;
		/// <summary>The decoder of System.Web's chunks once the step took them (TakeChunks); null: the bytes are the body's.</summary>
		protected ChunkedBody Chunks;
		/// <summary>The application completed the answer while the step held it: it is ended after FinishAsync.</summary>
		protected bool CompletePending;

		protected ResponseBodyWrapper(Core.HttpContext context)
		{
			Context = context;
			Inner = context.Features.Get<Core.Features.IHttpResponseBodyFeature>();
		}

		/// <summary>
		/// The application's pipeline run with this body in place of the one before it (put back whatever happens), then the
		/// step's end (FinishAsync), then the completion the application asked for while it was held.
		/// </summary>
		internal async Task RunAsync(Func<Task> next)
		{
			Context.Features.Set<Core.Features.IHttpResponseBodyFeature>(this);
			try
			{
				await next();
				await FlushWriterAsync();
			}
			finally
			{
				Context.Features.Set(Inner);
			}
			await FinishAsync();
			if (CompletePending) await Inner.CompleteAsync();
		}

		/// <summary>The step's end once the application's pipeline returned (its feature back in place): what it held sent.</summary>
		protected virtual Task FinishAsync() => Task.CompletedTask;

		protected Task FlushWriterAsync() => writer == null ? Task.CompletedTask : writer.FlushAsync().AsTask();

		/// <summary>System.Web's chunks to be read back from now on, when the answer's header says it chunked it (the header taken away).</summary>
		protected void TakeChunks() => Chunks = ChunkedBody.Take(Context);

		/// <summary>The bytes written, System.Web's chunks read back, into what the step holds or changes.</summary>
		protected void WriteBody(ReadOnlySpan<byte> data, Stream target)
		{
			if (Chunks != null) Chunks.Decode(data, target);
			else target.Write(data);
		}

		/// <summary>WriteBody's asynchronous form: into a held buffer as it is; to another stream (a compressor, the next step's) asynchronously.</summary>
		protected ValueTask WriteBodyAsync(ReadOnlyMemory<byte> data, Stream target, CancellationToken cancellationToken)
		{
			if (Chunks == null) return target.WriteAsync(data, cancellationToken);
			if (target is MemoryStream held)
			{
				Chunks.Decode(data.Span, held);
				return default;
			}
			var decoded = new MemoryStream();
			Chunks.Decode(data.Span, decoded);
			return target.WriteAsync(new ReadOnlyMemory<byte>(decoded.GetBuffer(), 0, (int)decoded.Length), cancellationToken);
		}

		/// <summary>The step's whole answer: its Content-Length, and its body but to a HEAD request (HTTP's HEAD: the headers only).</summary>
		protected async Task SendWholeAsync(byte[] content)
		{
			Context.Response.ContentLength = content.Length;
			if (!Core.HttpMethods.IsHead(Context.Request.Method)) await Inner.Stream.WriteAsync(content, 0, content.Length);
		}

		/// <summary>A file sent (SendFileAsync: from its offset, count bytes or to its end) written into what the step holds or sends.</summary>
		protected static async Task CopyFileAsync(string path, long offset, long? count, Stream target, CancellationToken cancellationToken)
		{
			using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, true);
			file.Seek(offset, SeekOrigin.Begin);
			if (count == null)
			{
				await file.CopyToAsync(target, cancellationToken);
				return;
			}
			var chunk = new byte[64 * 1024];
			for (var left = count.Value; left > 0;)
			{
				var read = await file.ReadAsync(chunk, 0, (int)Math.Min(chunk.Length, left), cancellationToken);
				if (read == 0) break;
				await target.WriteAsync(chunk, 0, read, cancellationToken);
				left -= read;
			}
		}

		// IHttpResponseBodyFeature: the stream and the writer are this; starting, sending a file and completing the step's.
		public Stream Stream => this;
		public PipeWriter Writer => writer ??= PipeWriter.Create(this, new StreamPipeWriterOptions(leaveOpen: true));
		public void DisableBuffering() => Inner.DisableBuffering();
		public abstract Task StartAsync(CancellationToken cancellationToken = default);
		public abstract Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default);
		public abstract Task CompleteAsync();

		// A stream to write only.
		public sealed override bool CanRead => false;
		public sealed override bool CanSeek => false;
		public sealed override bool CanWrite => true;
		public sealed override long Length => throw new NotSupportedException();
		public sealed override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
		public sealed override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		public sealed override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public sealed override void SetLength(long value) => throw new NotSupportedException();
		public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
		public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
			WriteAsync(new ReadOnlyMemory<byte>(buffer, offset, count), cancellationToken).AsTask();
		public abstract override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default);
	}
}

#endif
