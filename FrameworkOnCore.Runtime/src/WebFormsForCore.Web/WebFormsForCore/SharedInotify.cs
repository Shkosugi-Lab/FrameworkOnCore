// Linux: the directory monitors' change notifications (FileChangesMonitor's DirectoryMonitor: a folder's web.config, its
// pages, a CacheDependency's files) from one inotify instance for the process, a watch for each folder, where a
// FileSystemWatcher each took an inotify instance of its own. inotify's instances are few per user (fs.inotify.
// max_user_instances, 128 on Ubuntu, shared by the user's processes; its watches are many: max_user_watches): a site of
// more folders monitored than that answered "Failed to start monitoring changes" (a configuration error) for the rest
// (GitHub's runners: SettingsTests' 800 folders). On Windows ReadDirectoryChangesW has no such limit. The notifications
// are .NET's FileSystemWatcher's on Linux for the same events (its filters, a rename paired by its cookie in the same
// folder, else a deletion and a creation, an overflow), so a monitor sees what it saw.

#if NETCOREAPP

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace System.Web
{
	internal static class SharedInotify
	{
		const uint IN_ACCESS = 0x1, IN_MODIFY = 0x2, IN_ATTRIB = 0x4, IN_MOVED_FROM = 0x40, IN_MOVED_TO = 0x80, IN_CREATE = 0x100,
			IN_DELETE = 0x200, IN_Q_OVERFLOW = 0x4000, IN_IGNORED = 0x8000, IN_ONLYDIR = 0x01000000, IN_EXCL_UNLINK = 0x04000000,
			IN_MASK_ADD = 0x20000000, IN_ISDIR = 0x40000000;
		const int IN_CLOEXEC = 0x80000, EINTR = 4;

		[DllImport("libc", SetLastError = true)] static extern int inotify_init1(int flags);
		[DllImport("libc", SetLastError = true, EntryPoint = "inotify_add_watch")] static extern int inotify_add_watch_libc(int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mask);

		// inotify_add_watch as the process finds it (dlsym of the main program: the libraries preloaded first): the
		// converted application's container preloads casefs, which finds "/app/members" in "/app/Members" as Windows does
		// (.NET's FileSystemWatcher calls it so). A DllImport of "libc" is libc's own: the folder of another case was none,
		// its monitoring failed (the corpus on Linux: "Failed to start monitoring changes to '/app/members'").
		static readonly IntPtr addWatch = NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "inotify_add_watch", out var found) ? found : IntPtr.Zero;

		static unsafe int inotify_add_watch(int fd, string path, uint mask, out int errno)
		{
			if (addWatch == IntPtr.Zero)
			{
				int result = inotify_add_watch_libc(fd, path, mask);
				errno = result < 0 ? Marshal.GetLastPInvokeError() : 0;
				return result;
			}
			var bytes = Encoding.UTF8.GetBytes(path + "\0");
			fixed (byte* name = bytes)
			{
				Marshal.SetLastSystemError(0);
				int result = ((delegate* unmanaged<int, byte*, uint, int>)addWatch)(fd, name, mask);
				errno = result < 0 ? Marshal.GetLastSystemError() : 0;
				return result;
			}
		}
		[DllImport("libc", SetLastError = true)] static extern int inotify_rm_watch(int fd, int wd);
		[DllImport("libc", SetLastError = true)] static extern nint read(int fd, byte[] buffer, nint count);

		sealed class Subscriber : IDisposable
		{
			public int Wd;
			public NotifyFilters Filters;
			public Action<FileAction, string> OnChange;
			public void Dispose() => Remove(this);
		}

		static readonly object gate = new object();
		static readonly Dictionary<int, List<Subscriber>> watches = new Dictionary<int, List<Subscriber>>();
		static int fd = -1;
		static bool unavailable;

		/// <summary>
		/// Watches the folder (its entries, not its subfolders'): the changes the filters ask for, to onChange (FileAction and
		/// the entry's name; Error, Overwhelming without one). False where the shared instance cannot be had (not Linux, no
		/// instance left): a FileSystemWatcher of its own then. A folder that cannot be watched throws.
		/// </summary>
		public static bool TryWatch(string directory, NotifyFilters filters, Action<FileAction, string> onChange, out IDisposable watch)
		{
			watch = null;
			if (!OperatingSystem.IsLinux()) return false;
			lock (gate)
			{
				if (unavailable) return false;
				if (fd < 0)
				{
					fd = inotify_init1(IN_CLOEXEC);
					if (fd < 0)
					{
						unavailable = true;
						return false;
					}
					new Thread(ReadLoop) { IsBackground = true, Name = "FrameworkOnCore inotify" }.Start();
				}
				int wd = inotify_add_watch(fd, directory, Mask(filters) | IN_ONLYDIR | IN_EXCL_UNLINK | IN_MASK_ADD, out int errno);
				if (wd < 0) throw new IOException($"inotify_add_watch {directory}: errno {errno}");
				var subscriber = new Subscriber { Wd = wd, Filters = filters, OnChange = onChange };
				if (!watches.TryGetValue(wd, out var list)) watches[wd] = list = new List<Subscriber>();
				list.Add(subscriber);
				watch = subscriber;
				return true;
			}
		}

		// .NET's FileSystemWatcher on Linux (TranslateFilters): the events of the filters.
		static uint Mask(NotifyFilters filters)
		{
			uint mask = 0;
			if ((filters & (NotifyFilters.Attributes | NotifyFilters.CreationTime | NotifyFilters.LastAccess | NotifyFilters.LastWrite | NotifyFilters.Security | NotifyFilters.Size)) != 0) mask |= IN_ATTRIB;
			if ((filters & NotifyFilters.LastAccess) != 0) mask |= IN_ACCESS;
			if ((filters & (NotifyFilters.LastWrite | NotifyFilters.Size)) != 0) mask |= IN_MODIFY;
			if ((filters & (NotifyFilters.FileName | NotifyFilters.DirectoryName)) != 0) mask |= IN_CREATE | IN_DELETE | IN_MOVED_FROM | IN_MOVED_TO;
			return mask;
		}

		static void Remove(Subscriber subscriber)
		{
			lock (gate)
			{
				if (!watches.TryGetValue(subscriber.Wd, out var list) || !list.Remove(subscriber)) return;
				if (list.Count > 0) return;
				watches.Remove(subscriber.Wd);
				inotify_rm_watch(fd, subscriber.Wd);
			}
		}

		static Subscriber[] SubscribersOf(int wd)
		{
			lock (gate) return watches.TryGetValue(wd, out var list) ? list.ToArray() : Array.Empty<Subscriber>();
		}

		static Subscriber[] All()
		{
			lock (gate)
			{
				var all = new List<Subscriber>();
				foreach (var list in watches.Values) all.AddRange(list);
				return all.ToArray();
			}
		}

		static void Raise(Subscriber[] subscribers, Func<Subscriber, bool> wants, FileAction action, string name)
		{
			foreach (var subscriber in subscribers)
			{
				if (!wants(subscriber)) continue;
				try { subscriber.OnChange(action, name); }
				catch (Exception) { }
			}
		}

		// A name's event is the subscriber's when its filters have the entry's kind (FileName, DirectoryName), as .NET's.
		static bool Named(Subscriber subscriber, bool directory) =>
			(subscriber.Filters & (directory ? NotifyFilters.DirectoryName : NotifyFilters.FileName)) != 0;

		static void ReadLoop()
		{
			var buffer = new byte[64 * 1024];
			for (; ; )
			{
				nint read = SharedInotify.read(fd, buffer, buffer.Length);
				if (read < 0)
				{
					if (Marshal.GetLastPInvokeError() == EINTR) continue;
					return;
				}
				// A move from a folder: renamed when the next event is the move into the same folder of the same cookie
				// (.NET pairs them so), else a deletion.
				(int Wd, uint Cookie, string Name, bool Directory)? movedFrom = null;
				void FlushMovedFrom()
				{
					if (movedFrom is { } from)
						Raise(SubscribersOf(from.Wd), s => Named(s, from.Directory), FileAction.Removed, from.Name);
					movedFrom = null;
				}
				for (int offset = 0; offset + 16 <= read;)
				{
					int wd = BitConverter.ToInt32(buffer, offset);
					uint mask = BitConverter.ToUInt32(buffer, offset + 4);
					uint cookie = BitConverter.ToUInt32(buffer, offset + 8);
					int length = (int)BitConverter.ToUInt32(buffer, offset + 12);
					string name = length > 0 ? Encoding.UTF8.GetString(buffer, offset + 16, length).TrimEnd('\0') : null;
					offset += 16 + length;
					bool directory = (mask & IN_ISDIR) != 0;

					if ((mask & IN_Q_OVERFLOW) != 0)
					{
						FlushMovedFrom();
						Raise(All(), s => true, FileAction.Overwhelming, null);
						continue;
					}
					if ((mask & IN_MOVED_TO) != 0 && movedFrom is { } from && from.Wd == wd && from.Cookie == cookie)
					{
						movedFrom = null;
						var subscribers = SubscribersOf(wd);
						Raise(subscribers, s => Named(s, directory), FileAction.RenamedOldName, from.Name);
						Raise(subscribers, s => Named(s, directory), FileAction.RenamedNewName, name);
						continue;
					}
					FlushMovedFrom();
					if ((mask & IN_IGNORED) != 0)
					{
						// The folder gone (deleted, its file system unmounted) while it was watched: its monitor's error,
						// as ReadDirectoryChangesW's when its folder goes.
						Subscriber[] gone;
						lock (gate)
						{
							gone = watches.TryGetValue(wd, out var list) ? list.ToArray() : Array.Empty<Subscriber>();
							watches.Remove(wd);
						}
						Raise(gone, s => true, FileAction.Error, null);
						continue;
					}
					if (name == null) continue;
					if ((mask & IN_MOVED_FROM) != 0) movedFrom = (wd, cookie, name, directory);
					else if ((mask & (IN_CREATE | IN_MOVED_TO)) != 0) Raise(SubscribersOf(wd), s => Named(s, directory), FileAction.Added, name);
					else if ((mask & IN_DELETE) != 0) Raise(SubscribersOf(wd), s => Named(s, directory), FileAction.Removed, name);
					else if ((mask & (IN_MODIFY | IN_ATTRIB | IN_ACCESS)) != 0) Raise(SubscribersOf(wd), s => (Mask(s.Filters) & mask) != 0, FileAction.Modified, name);
				}
				FlushMovedFrom();
			}
		}
	}
}

#endif
