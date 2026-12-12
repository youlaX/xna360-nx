// XNA 3.1 storage, in the shape the game calls (StorageDevice.OpenContainer(string, bool, out bool) is the Xbox Live
// Arcade XNA's form). Saves go to one folder per container under the save root.
// Save root: XNA31COMPAT_SAVE_DIR, else sdmc:/switch/<title>/save on the Switch, else LocalApplicationData/<title>.
// Folders under a device path (sdmc:/...) are made with mkdir: see Paths.EnsureDirectory.
using System;
using System.IO;

namespace Microsoft.Xna.Framework.Storage
{
	public sealed class StorageDevice
	{
		internal StorageDevice() { }

		public bool IsConnected { get { return true; } }

		public long FreeSpace { get { return 512L * 1024 * 1024; } }

		/// <summary>The first bool is taken as "create if missing" and the out bool as "it was created now"; both
		/// meanings are inferred, not documented. Check with the game's saves.</summary>
		public StorageContainer OpenContainer(string titleName, bool createIfMissing, out bool created)
		{
			string path = System.IO.Path.Combine(Xna31Compat.Paths.SaveRoot, titleName);
			created = Xna31Compat.Paths.EnsureDirectory(path);
			return new StorageContainer(path);
		}
	}

	public sealed class StorageContainer : IDisposable
	{
		internal StorageContainer(string path) { Path = path; }

		public string Path { get; private set; }

		public bool IsDisposed { get; private set; }

		/// <summary>Where the game's own files are: the folder the game runs from.</summary>
		public static string TitleLocation { get { return Xna31Compat.Paths.TitleRoot; } }

		public void Dispose() { IsDisposed = true; }
	}
}

namespace Xna31Compat
{
	public static class Paths
	{
		public static string Title = Environment.GetEnvironmentVariable("XNA31COMPAT_TITLE") ?? "dishwasher-nx";

		public static string TitleRoot
		{
			get { return Environment.GetEnvironmentVariable("XNA31COMPAT_TITLE_DIR") ?? AppContext.BaseDirectory; }
		}

		public static string SaveRoot
		{
			get
			{
				string dir = Environment.GetEnvironmentVariable("XNA31COMPAT_SAVE_DIR");
				if (dir == null)
				{
					dir = Directory.Exists("sdmc:/switch")
						? "sdmc:/switch/" + Title + "/save"
						: System.IO.Path.Combine(Environment.GetFolderPath(
							Environment.SpecialFolder.LocalApplicationData), Title, "save");
				}
				EnsureDirectory(dir);
				return dir;
			}
		}

		/// <summary>Creates a folder and its parents; true if the folder did not exist before. Switch paths carry a
		/// device ("sdmc:/..."): .NET's Directory.CreateDirectory asserts that a full path starts with '/', so those
		/// are made with the runtime's own mkdir (libSystem.Native, which mono-nx provides), one level at a time.</summary>
		public static bool EnsureDirectory(string path)
		{
			int colon = path.IndexOf(":/", StringComparison.Ordinal);
			if (colon <= 0 || path.IndexOf('/') < colon)
			{
				bool existed = Directory.Exists(path);
				Directory.CreateDirectory(path);
				return !existed;
			}
			string device = path.Substring(0, colon + 2);
			string[] parts = path.Substring(colon + 2).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
			string current = device;
			bool createdLast = false;
			foreach (string part in parts)
			{
				current = current.EndsWith("/") ? current + part : current + "/" + part;
				createdLast = MkDir(current, 0x1FF) == 0;       // -1 with EEXIST when it is there already
			}
			return createdLast;
		}

		[System.Runtime.InteropServices.DllImport("libSystem.Native", EntryPoint = "SystemNative_MkDir")]
		static extern int MkDir([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, int mode);
	}

	/// <summary>An IAsyncResult that is complete when made. Its callback runs at once, inside the Begin call.</summary>
	public sealed class DoneResult : IAsyncResult
	{
		public DoneResult(object state, object value) { AsyncState = state; Value = value; }

		public object Value { get; private set; }
		public object AsyncState { get; private set; }
		public System.Threading.WaitHandle AsyncWaitHandle
		{
			get { return new System.Threading.ManualResetEvent(true); }
		}
		public bool CompletedSynchronously { get { return true; } }
		public bool IsCompleted { get { return true; } }

		public static IAsyncResult Run(AsyncCallback callback, object state, object value)
		{
			var r = new DoneResult(state, value);
			if (callback != null) callback(r);
			return r;
		}
	}
}
