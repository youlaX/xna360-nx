// XNA 3.1 GamerServices (Xbox Live Arcade form), offline. Every member the ported games reference is here with the
// exact signature their IL uses (engine/xna360/cil_refs.py lists them; a new game adds what it needs); behaviour:
// - Player One is always signed in; another player is signed in once their pad is connected, and stays signed in.
// - Nobody is signed in to Xbox Live; online privileges are off, so the game keeps to local play.
// - The Guide is never visible and its screens do nothing; the storage selector returns the device at once.
// - Not a trial: the full game.
// - Achievements are kept in <save root>/achievements.txt, one key per line.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Storage;
using Xna31Compat;

namespace Microsoft.Xna.Framework.GamerServices
{
	public enum ConsoleRegion { NorthAmerica = 0 }      // only read; offline we report North America
	public enum NotificationPosition { TopLeft, TopCenter, TopRight, CenterLeft, Center, CenterRight, BottomLeft, BottomCenter, BottomRight }

	public class Gamer
	{
		internal Gamer(string gamertag) { Gamertag = gamertag; }

		public string Gamertag { get; internal set; }

		public static SignedInGamerCollection SignedInGamers
		{
			get { LocalProfiles.Refresh(); return LocalProfiles.Collection; }
		}

		public override string ToString() { return Gamertag; }
	}

	public class GamerCollection<T> : ReadOnlyCollection<T> where T : Gamer
	{
		internal GamerCollection(IList<T> list) : base(list) { }

		public new GamerCollectionEnumerator GetEnumerator() { return new GamerCollectionEnumerator(this); }

		public struct GamerCollectionEnumerator : IEnumerator<T>
		{
			readonly GamerCollection<T> collection;
			int index;

			internal GamerCollectionEnumerator(GamerCollection<T> collection)
			{
				this.collection = collection;
				index = -1;
			}

			public T Current { get { return collection[index]; } }
			object System.Collections.IEnumerator.Current { get { return Current; } }
			public bool MoveNext() { return ++index < collection.Count; }
			public void Reset() { index = -1; }
			public void Dispose() { }
		}
	}

	public sealed class SignedInGamerCollection : GamerCollection<SignedInGamer>
	{
		internal SignedInGamerCollection(IList<SignedInGamer> list) : base(list) { }

		public SignedInGamer this[PlayerIndex index]
		{
			get
			{
				foreach (SignedInGamer g in this)
					if (g.PlayerIndex == index) return g;
				return null;
			}
		}
	}

	public sealed class FriendGamer : Gamer
	{
		internal FriendGamer(string gamertag) : base(gamertag) { }

		public bool FriendRequestReceivedFrom { get { return false; } }
		public bool FriendRequestSentTo { get { return false; } }
	}

	public sealed class FriendCollection : GamerCollection<FriendGamer>
	{
		internal FriendCollection() : base(new List<FriendGamer>()) { }
	}

	public sealed class GamerPresence
	{
		public PropertyDictionary Properties { get; } = new PropertyDictionary();

		public string PresenceMode { get; set; }
	}

	public sealed class GamerPrivileges
	{
		public bool AllowOnlineSessions { get { return false; } }
	}

	public sealed class PropertyDictionary
	{
		readonly Dictionary<string, object> values = new Dictionary<string, object>();

		public bool ContainsKey(string key) { return values.ContainsKey(key); }

		public object this[string key]
		{
			get { object v; return values.TryGetValue(key, out v) ? v : null; }
			set { values[key] = value; }
		}
	}

	public sealed class Achievement
	{
		internal Achievement(string key, bool earned) { Key = key; IsEarned = earned; }

		public string Key { get; private set; }
		public bool IsEarned { get; private set; }
	}

	public sealed class AchievementCollection : ReadOnlyCollection<Achievement>
	{
		internal AchievementCollection(IList<Achievement> list) : base(list) { }

		public new IEnumerator<Achievement> GetEnumerator() { return base.GetEnumerator(); }
	}

	public sealed class SignedInEventArgs : EventArgs
	{
		internal SignedInEventArgs(SignedInGamer gamer) { Gamer = gamer; }
		public SignedInGamer Gamer { get; private set; }
	}

	public sealed class SignedOutEventArgs : EventArgs
	{
		internal SignedOutEventArgs(SignedInGamer gamer) { Gamer = gamer; }
		public SignedInGamer Gamer { get; private set; }
	}

	public sealed class SignedInGamer : Gamer
	{
		internal SignedInGamer(PlayerIndex index) : base("Player " + ((int)index + 1)) { PlayerIndex = index; }

		public PlayerIndex PlayerIndex { get; private set; }
		public bool IsGuest { get { return false; } }
		public bool IsSignedInToLive { get { return false; } }
		public int PartySize { get { return 0; } }
		public GamerPresence Presence { get; } = new GamerPresence();
		public GamerPrivileges Privileges { get; } = new GamerPrivileges();

		public static event EventHandler<SignedInEventArgs> SignedIn;
		public static event EventHandler<SignedOutEventArgs> SignedOut;

		internal static void RaiseSignedIn(SignedInGamer g)
		{
			var h = SignedIn;
			if (h != null) h(null, new SignedInEventArgs(g));
		}

		internal static void RaiseSignedOut(SignedInGamer g)
		{
			var h = SignedOut;
			if (h != null) h(null, new SignedOutEventArgs(g));
		}

		public void AwardAchievement(string achievementKey) { LocalAchievements.Award(achievementKey); }

		public IAsyncResult BeginAwardAchievement(string achievementKey, AsyncCallback callback, object state)
		{
			LocalAchievements.Award(achievementKey);
			return DoneResult.Run(callback, state, null);
		}

		public void EndAwardAchievement(IAsyncResult result) { }

		public void AwardGamerPicture(string key) { }

		public void EndAwardGamerPicture(IAsyncResult result) { }

		public IAsyncResult BeginGetAchievements(AsyncCallback callback, object state)
		{
			return DoneResult.Run(callback, state, LocalAchievements.Collection());
		}

		public AchievementCollection EndGetAchievements(IAsyncResult result)
		{
			return (AchievementCollection)((DoneResult)result).Value;
		}

		public FriendCollection GetFriends() { return new FriendCollection(); }
	}

	public static class Guide
	{
		public static bool IsVisible { get { return false; } }
		public static bool IsTrialMode { get { return false; } }
		public static bool SimulateTrialMode { get { return false; } }
		public static ConsoleRegion ConsoleRegion { get { return ConsoleRegion.NorthAmerica; } }
		public static NotificationPosition NotificationPosition { get; set; }

		public static IAsyncResult BeginShowStorageDeviceSelector(PlayerIndex player, AsyncCallback callback,
			object state)
		{
			return DoneResult.Run(callback, state, new StorageDevice());
		}

		public static StorageDevice EndShowStorageDeviceSelector(IAsyncResult result)
		{
			return (StorageDevice)((DoneResult)result).Value;
		}

		public static void ShowSignIn(int paneCount, bool onlineOnly) { LocalProfiles.Refresh(); }
		public static void ShowAchievements(PlayerIndex player) { }
		public static void ShowFriends(PlayerIndex player) { }
		public static void ShowGamerCard(PlayerIndex player, Gamer gamer) { }
		public static void ShowMarketplace(PlayerIndex player, ulong offerId) { }
		public static void ShowParty(PlayerIndex player) { }
		public static void ShowPartySessions(PlayerIndex player) { }
	}

	public class GamerServicesComponent : GameComponent
	{
		public GamerServicesComponent(Game game) : base(game) { }

		public override void Update(GameTime gameTime)
		{
			LocalProfiles.Refresh();
			base.Update(gameTime);
		}
	}

	static class LocalProfiles
	{
		static readonly List<SignedInGamer> list = new List<SignedInGamer>();
		internal static readonly SignedInGamerCollection Collection = new SignedInGamerCollection(list);
		static readonly SignedInGamer[] byIndex = new SignedInGamer[4];

		internal static void Refresh()
		{
			for (int i = 0; i < 4; i++)
			{
				if (byIndex[i] != null) continue;
				var index = (PlayerIndex)i;
				if (i == 0 || GamePad.GetState(index).IsConnected)
				{
					var g = new SignedInGamer(index);
					byIndex[i] = g;
					list.Add(g);
					list.Sort((a, b) => a.PlayerIndex.CompareTo(b.PlayerIndex));
					SignedInGamer.RaiseSignedIn(g);
				}
			}
		}
	}

	static class LocalAchievements
	{
		static string File { get { return Path.Combine(Paths.SaveRoot, "achievements.txt"); } }

		internal static void Award(string key)
		{
			var earned = Earned();
			if (earned.Contains(key)) return;
			System.IO.File.AppendAllText(File, key + "\n");
		}

		static HashSet<string> Earned()
		{
			var set = new HashSet<string>();
			if (System.IO.File.Exists(File))
				foreach (var line in System.IO.File.ReadAllLines(File))
					if (line.Length > 0) set.Add(line);
			return set;
		}

		internal static AchievementCollection Collection()
		{
			var list = new List<Achievement>();
			foreach (var key in Earned()) list.Add(new Achievement(key, true));
			return new AchievementCollection(list);
		}
	}
}
