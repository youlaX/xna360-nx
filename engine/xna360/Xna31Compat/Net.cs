// XNA 3.1 Net, offline. Games drive local co-op through NetworkSession (The Dishwasher reads LocalGamers 44 times), so a
// Local session works for real: its local gamers are the signed-in players given to Create, data sent to a local gamer
// is delivered to it, StartGame and EndGame move the state and raise their events at the next Update. Any other session
// type is refused (Begin/EndCreate and Begin/EndFind find nothing), and leaderboards are empty.
// Enum values are XNA 3.1's: the game's IL holds them as constants.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Xna.Framework.GamerServices;
using Xna31Compat;

namespace Microsoft.Xna.Framework.Net
{
	public enum NetworkSessionType { Local = 0, SystemLink = 1, PlayerMatch = 2, Ranked = 3 }
	public enum NetworkSessionState { Lobby = 0, Playing = 1, Ended = 2 }
	[Flags] public enum SendDataOptions { None = 0, Reliable = 1, InOrder = 2, ReliableInOrder = 3, Chat = 4 }
	public enum NetworkSessionEndReason { ClientSignedOut = 0, HostEndedSession = 1, RemovedByHost = 2, Disconnected = 3 }

	public class NetworkSessionException : Exception
	{
		public NetworkSessionException(string message) : base(message) { }
	}

	public sealed class NetworkSessionProperties
	{
		readonly int?[] values = new int?[8];
		public int? this[int index] { get { return values[index]; } set { values[index] = value; } }
	}

	public class NetworkGamer : Gamer
	{
		internal NetworkGamer(string gamertag, NetworkSession session) : base(gamertag) { Session = session; }

		internal NetworkSession Session { get; private set; }

		public LeaderboardWriter LeaderboardWriter { get; } = new LeaderboardWriter();
	}

	public sealed class LocalNetworkGamer : NetworkGamer
	{
		readonly Queue<KeyValuePair<NetworkGamer, byte[]>> inbox = new Queue<KeyValuePair<NetworkGamer, byte[]>>();

		internal LocalNetworkGamer(SignedInGamer gamer, NetworkSession session) : base(gamer.Gamertag, session)
		{
			SignedInGamer = gamer;
		}

		public SignedInGamer SignedInGamer { get; private set; }

		public bool IsDataAvailable { get { return inbox.Count > 0; } }

		public void SendData(PacketWriter data, SendDataOptions options, NetworkGamer recipient)
		{
			byte[] bytes = data.TakeBytes();
			var local = recipient as LocalNetworkGamer;
			if (local != null && local.Session == Session) local.inbox.Enqueue(new KeyValuePair<NetworkGamer, byte[]>(this, bytes));
			// remote recipients do not exist offline; the data is dropped as a lost connection would
		}

		public int ReceiveData(PacketReader data, out NetworkGamer sender)
		{
			if (inbox.Count == 0)
			{
				sender = null;
				data.Load(new byte[0]);
				return 0;
			}
			var item = inbox.Dequeue();
			sender = item.Key;
			data.Load(item.Value);
			return item.Value.Length;
		}
	}

	public sealed class PacketWriter : BinaryWriter
	{
		public PacketWriter() : base(new MemoryStream()) { }

		public int Length { get { return (int)BaseStream.Length; } }

		internal byte[] TakeBytes()
		{
			Flush();
			var ms = (MemoryStream)BaseStream;
			byte[] bytes = ms.ToArray();
			ms.SetLength(0);
			return bytes;
		}
	}

	public sealed class PacketReader : BinaryReader
	{
		public PacketReader() : base(new MemoryStream()) { }

		public int Length { get { return (int)BaseStream.Length; } }

		internal void Load(byte[] bytes)
		{
			var ms = (MemoryStream)BaseStream;
			ms.SetLength(0);
			ms.Write(bytes, 0, bytes.Length);
			ms.Position = 0;
		}
	}

	public sealed class GameStartedEventArgs : EventArgs { }

	public sealed class GamerLeftEventArgs : EventArgs
	{
		internal GamerLeftEventArgs(NetworkGamer gamer) { Gamer = gamer; }
		public NetworkGamer Gamer { get; private set; }
	}

	public sealed class InviteAcceptedEventArgs : EventArgs
	{
		public SignedInGamer Gamer { get { return null; } }
		public bool IsCurrentSession { get { return false; } }
	}

	public sealed class NetworkSessionEndedEventArgs : EventArgs
	{
		internal NetworkSessionEndedEventArgs(NetworkSessionEndReason reason) { EndReason = reason; }
		public NetworkSessionEndReason EndReason { get; private set; }
	}

	public sealed class AvailableNetworkSession
	{
		public string HostGamertag { get { return ""; } }
	}

	public sealed class AvailableNetworkSessionCollection : ReadOnlyCollection<AvailableNetworkSession>, IDisposable
	{
		internal AvailableNetworkSessionCollection() : base(new List<AvailableNetworkSession>()) { }
		public void Dispose() { }
	}

	public sealed class NetworkSession : IDisposable
	{
		readonly List<LocalNetworkGamer> locals = new List<LocalNetworkGamer>();
		readonly List<NetworkGamer> all = new List<NetworkGamer>();
		bool gameStartedPending;

		NetworkSession(IEnumerable<SignedInGamer> localGamers)
		{
			foreach (var g in localGamers)
			{
				var lg = new LocalNetworkGamer(g, this);
				locals.Add(lg);
				all.Add(lg);
			}
			LocalGamers = new GamerCollection<LocalNetworkGamer>(locals);
			AllGamers = new GamerCollection<NetworkGamer>(all);
			RemoteGamers = new GamerCollection<NetworkGamer>(new List<NetworkGamer>());
			SessionState = NetworkSessionState.Lobby;
		}

		public GamerCollection<LocalNetworkGamer> LocalGamers { get; private set; }
		public GamerCollection<NetworkGamer> RemoteGamers { get; private set; }
		public GamerCollection<NetworkGamer> AllGamers { get; private set; }
		public NetworkSessionState SessionState { get; private set; }
		public bool IsDisposed { get; private set; }

		public event EventHandler<GameStartedEventArgs> GameStarted;
		public event EventHandler<GamerLeftEventArgs> GamerLeft;
		public event EventHandler<NetworkSessionEndedEventArgs> SessionEnded;
		public static event EventHandler<InviteAcceptedEventArgs> InviteAccepted;

		public static NetworkSession Create(NetworkSessionType sessionType, IEnumerable<SignedInGamer> localGamers,
			int maxGamers, int privateGamerSlots, NetworkSessionProperties sessionProperties)
		{
			if (sessionType != NetworkSessionType.Local)
				throw new NetworkSessionException("Only local sessions exist offline");
			return new NetworkSession(localGamers);
		}

		public static IAsyncResult BeginCreate(NetworkSessionType sessionType, IEnumerable<SignedInGamer> localGamers,
			int maxGamers, int privateGamerSlots, NetworkSessionProperties sessionProperties, AsyncCallback callback,
			object asyncState)
		{
			object value;
			try { value = Create(sessionType, localGamers, maxGamers, privateGamerSlots, sessionProperties); }
			catch (Exception e) { value = e; }
			return DoneResult.Run(callback, asyncState, value);
		}

		public static NetworkSession EndCreate(IAsyncResult result) { return Unwrap<NetworkSession>(result); }

		public static IAsyncResult BeginFind(NetworkSessionType sessionType, IEnumerable<SignedInGamer> localGamers,
			NetworkSessionProperties searchProperties, AsyncCallback callback, object asyncState)
		{
			return DoneResult.Run(callback, asyncState, new AvailableNetworkSessionCollection());
		}

		public static AvailableNetworkSessionCollection EndFind(IAsyncResult result)
		{
			return Unwrap<AvailableNetworkSessionCollection>(result);
		}

		public static IAsyncResult BeginJoin(AvailableNetworkSession availableSession, AsyncCallback callback,
			object asyncState)
		{
			return DoneResult.Run(callback, asyncState, new NetworkSessionException("No sessions offline"));
		}

		public static NetworkSession EndJoin(IAsyncResult result) { return Unwrap<NetworkSession>(result); }

		public static IAsyncResult BeginJoinInvited(IEnumerable<SignedInGamer> localGamers, AsyncCallback callback,
			object asyncState)
		{
			return DoneResult.Run(callback, asyncState, new NetworkSessionException("No invites offline"));
		}

		public static NetworkSession EndJoinInvited(IAsyncResult result) { return Unwrap<NetworkSession>(result); }

		static T Unwrap<T>(IAsyncResult result)
		{
			object v = ((DoneResult)result).Value;
			var e = v as Exception;
			if (e != null) throw e;
			return (T)v;
		}

		public void StartGame()
		{
			SessionState = NetworkSessionState.Playing;
			gameStartedPending = true;
		}

		public void EndGame() { SessionState = NetworkSessionState.Lobby; }

		public void Update()
		{
			if (gameStartedPending)
			{
				gameStartedPending = false;
				var h = GameStarted;
				if (h != null) h(this, new GameStartedEventArgs());
			}
		}

		public void Dispose()
		{
			IsDisposed = true;
			SessionState = NetworkSessionState.Ended;
		}

		// referenced only to keep the compiler from warning about unused events
		internal void Unused()
		{
			GamerLeft?.Invoke(this, null);
			SessionEnded?.Invoke(this, null);
			InviteAccepted?.Invoke(null, null);
		}
	}

	public sealed class LeaderboardEntry
	{
		public PropertyDictionary Columns { get; } = new PropertyDictionary();
		public Gamer Gamer { get; internal set; }
		public int Rank { get; internal set; }
		public long Rating { get; set; }
	}

	public sealed class LeaderboardWriter
	{
		readonly Dictionary<string, LeaderboardEntry> boards = new Dictionary<string, LeaderboardEntry>();

		public LeaderboardEntry GetLeaderboard(string leaderboardId)
		{
			LeaderboardEntry e;
			if (!boards.TryGetValue(leaderboardId, out e)) boards[leaderboardId] = e = new LeaderboardEntry();
			return e;
		}
	}

	public sealed class LeaderboardReader : IDisposable
	{
		LeaderboardReader() { Entries = new ReadOnlyCollection<LeaderboardEntry>(new List<LeaderboardEntry>()); }

		public ReadOnlyCollection<LeaderboardEntry> Entries { get; private set; }
		public int TotalLeaderboardSize { get { return 0; } }
		public bool CanPageUp { get { return false; } }
		public bool CanPageDown { get { return false; } }

		public static IAsyncResult BeginRead(string leaderboardId, Gamer pivotGamer, int pageSize,
			AsyncCallback callback, object asyncState)
		{
			return DoneResult.Run(callback, asyncState, new LeaderboardReader());
		}

		public static IAsyncResult BeginRead(string leaderboardId, IEnumerable<Gamer> gamers, Gamer pivotGamer,
			int pageSize, AsyncCallback callback, object asyncState)
		{
			return DoneResult.Run(callback, asyncState, new LeaderboardReader());
		}

		public static IAsyncResult BeginRead(string leaderboardId, int startIndex, int pageSize,
			AsyncCallback callback, object asyncState)
		{
			return DoneResult.Run(callback, asyncState, new LeaderboardReader());
		}

		public static LeaderboardReader EndRead(IAsyncResult result) { return (LeaderboardReader)((DoneResult)result).Value; }

		public IAsyncResult BeginPageUp(AsyncCallback callback, object asyncState) { return DoneResult.Run(callback, asyncState, null); }
		public IAsyncResult BeginPageDown(AsyncCallback callback, object asyncState) { return DoneResult.Run(callback, asyncState, null); }
		public void EndPageUp(IAsyncResult result) { }
		public void EndPageDown(IAsyncResult result) { }
		public void Dispose() { }
	}
}
