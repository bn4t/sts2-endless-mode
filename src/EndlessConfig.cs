using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace EndlessMode;

/// <summary>Optional per-loop curse relics. Values are bit positions in <see cref="EndlessSettings.RewardFlags"/>.</summary>
public enum EndlessOptionalReward
{
	MimicInfestation = 0,
	TimeMaze = 1,
	Muzzle = 2,
	HorribleTrophy = 3,
}

/// <summary>
/// The settings that change gameplay. In multiplayer every peer must use the same values, so a snapshot of the
/// host's settings is carried by the vote and stored in the run (see <see cref="EndlessRunModifier"/>).
/// </summary>
public readonly record struct EndlessSettings(int SpearPercent, int ShieldPercent, int RewardFlags)
{
	public const int DefaultSpearPercent = 50;
	public const int DefaultShieldPercent = 75;
	public const int MinPercent = 0;
	public const int MaxPercent = 300;
	public const int PercentStep = 5;
	public const int AllRewardFlags = 0b1111;

	public static EndlessSettings Default => new(DefaultSpearPercent, DefaultShieldPercent, AllRewardFlags);

	public EndlessSettings Normalized() => new(ClampPercent(SpearPercent), ClampPercent(ShieldPercent), RewardFlags & AllRewardFlags);

	public bool IsRewardEnabled(EndlessOptionalReward reward) => (RewardFlags & (1 << (int)reward)) != 0;

	public static int ClampPercent(int percent) => Math.Clamp(percent, MinPercent, MaxPercent);

	public override string ToString() => $"spear={SpearPercent}% shield={ShieldPercent}% rewards=0b{Convert.ToString(RewardFlags, 2).PadLeft(4, '0')}";
}

/// <summary>Local, per-machine configuration stored at user://EndlessMode/config.json.</summary>
internal sealed class EndlessConfig
{
	private const string FileName = "config.json";
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
	private static readonly object Gate = new();
	private static EndlessConfig? _current;

	[JsonPropertyName("plague_spear_percent")]
	public int PlagueSpearPercent { get; set; } = EndlessSettings.DefaultSpearPercent;

	[JsonPropertyName("plague_shield_percent")]
	public int PlagueShieldPercent { get; set; } = EndlessSettings.DefaultShieldPercent;

	[JsonPropertyName("grant_mimic_infestation")]
	public bool GrantMimicInfestation { get; set; } = true;

	[JsonPropertyName("grant_time_maze")]
	public bool GrantTimeMaze { get; set; } = true;

	[JsonPropertyName("grant_muzzle")]
	public bool GrantMuzzle { get; set; } = true;

	[JsonPropertyName("grant_horrible_trophy")]
	public bool GrantHorribleTrophy { get; set; } = true;

	private static EndlessConfig Current
	{
		get
		{
			lock (Gate)
			{
				return _current ??= Load();
			}
		}
	}

	/// <summary>The local settings as a gameplay snapshot.</summary>
	public static EndlessSettings LocalSettings
	{
		get
		{
			EndlessConfig c = Current;
			int flags = 0;
			if (c.GrantMimicInfestation) flags |= 1 << (int)EndlessOptionalReward.MimicInfestation;
			if (c.GrantTimeMaze) flags |= 1 << (int)EndlessOptionalReward.TimeMaze;
			if (c.GrantMuzzle) flags |= 1 << (int)EndlessOptionalReward.Muzzle;
			if (c.GrantHorribleTrophy) flags |= 1 << (int)EndlessOptionalReward.HorribleTrophy;
			return new EndlessSettings(c.PlagueSpearPercent, c.PlagueShieldPercent, flags).Normalized();
		}
	}

	public static void SetSpearPercent(int percent) => Update(c => c.PlagueSpearPercent = EndlessSettings.ClampPercent(percent));

	public static void SetShieldPercent(int percent) => Update(c => c.PlagueShieldPercent = EndlessSettings.ClampPercent(percent));

	public static void SetRewardEnabled(EndlessOptionalReward reward, bool enabled) => Update(c =>
	{
		switch (reward)
		{
			case EndlessOptionalReward.MimicInfestation: c.GrantMimicInfestation = enabled; break;
			case EndlessOptionalReward.TimeMaze: c.GrantTimeMaze = enabled; break;
			case EndlessOptionalReward.Muzzle: c.GrantMuzzle = enabled; break;
			case EndlessOptionalReward.HorribleTrophy: c.GrantHorribleTrophy = enabled; break;
		}
	});

	private static void Update(Action<EndlessConfig> change)
	{
		lock (Gate)
		{
			EndlessConfig c = _current ??= Load();
			change(c);
			c.Normalize();
			Write(c);
		}
	}

	private void Normalize()
	{
		PlagueSpearPercent = EndlessSettings.ClampPercent(PlagueSpearPercent);
		PlagueShieldPercent = EndlessSettings.ClampPercent(PlagueShieldPercent);
	}

	private static string? GetPath()
	{
		try
		{
			return Path.Combine(ProjectSettings.GlobalizePath("user://"), ModInfo.Id, FileName);
		}
		catch (Exception ex)
		{
			Log.Warn($"[{ModInfo.Id}] Could not resolve config path: {ex.Message}");
			return null;
		}
	}

	private static EndlessConfig Load()
	{
		string? path = GetPath();
		if (path == null)
		{
			return new EndlessConfig();
		}

		try
		{
			if (File.Exists(path))
			{
				EndlessConfig? loaded = JsonSerializer.Deserialize<EndlessConfig>(File.ReadAllText(path), JsonOptions);
				if (loaded != null)
				{
					loaded.Normalize();
					return loaded;
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[{ModInfo.Id}] Config at {path} is unreadable, using defaults: {ex.Message}");
		}

		EndlessConfig fresh = new();
		Write(fresh);
		return fresh;
	}

	// Never throws: a failing disk must not break the mod or the game.
	private static void Write(EndlessConfig config)
	{
		string? path = GetPath();
		if (path == null)
		{
			return;
		}

		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			string temp = path + ".tmp";
			File.WriteAllText(temp, JsonSerializer.Serialize(config, JsonOptions));
			File.Move(temp, path, overwrite: true);
		}
		catch (Exception ex)
		{
			Log.Warn($"[{ModInfo.Id}] Could not write config {path}: {ex.Message}");
		}
	}
}
