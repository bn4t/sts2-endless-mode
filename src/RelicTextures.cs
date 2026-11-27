using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace EndlessMode;

/// <summary>
/// Relic art is embedded in the DLL (no Godot import step needed) and turned into textures on first use.
/// The outline is a dilated white silhouette of the icon, matching the shape of the game's outline atlas.
/// </summary>
internal static class RelicTextures
{
	private static readonly Dictionary<string, Texture2D> Icons = new(StringComparer.Ordinal);
	private static readonly Dictionary<string, Texture2D> Outlines = new(StringComparer.Ordinal);
	private static readonly HashSet<string> Failed = new(StringComparer.Ordinal);

	public static Texture2D? GetIcon(EndlessRelicBase relic) => Get(relic.EmbeddedIconResourceName, outline: false);

	public static Texture2D? GetOutline(EndlessRelicBase relic) => Get(relic.EmbeddedIconResourceName, outline: true);

	/// <summary>The run modifier (top bar, run history) uses the Plague Spear art.</summary>
	public static Texture2D? GetModifierIcon() => Get($"{ModInfo.Id}.images.relics.spear.png", outline: false);

	private static Texture2D? Get(string resourceName, bool outline)
	{
		Dictionary<string, Texture2D> cache = outline ? Outlines : Icons;
		if (cache.TryGetValue(resourceName, out Texture2D? cached) && IsUsable(cached))
		{
			return cached;
		}

		if (Failed.Contains(resourceName))
		{
			return null;
		}

		try
		{
			using Stream? stream = typeof(RelicTextures).Assembly.GetManifestResourceStream(resourceName);
			if (stream == null)
			{
				Failed.Add(resourceName);
				Log.Warn($"[{ModInfo.Id}] Missing embedded relic art {resourceName}");
				return null;
			}

			using MemoryStream buffer = new();
			stream.CopyTo(buffer);
			Image image = new();
			Error error = image.LoadPngFromBuffer(buffer.ToArray());
			if (error != Error.Ok)
			{
				Failed.Add(resourceName);
				Log.Warn($"[{ModInfo.Id}] Could not decode relic art {resourceName}: {error}");
				return null;
			}

			Texture2D texture = ImageTexture.CreateFromImage(outline ? MakeOutline(image) : image);
			cache[resourceName] = texture;
			return texture;
		}
		catch (Exception ex)
		{
			Failed.Add(resourceName);
			Log.Warn($"[{ModInfo.Id}] Relic art {resourceName} failed to load: {ex.Message}");
			return null;
		}
	}

	private static Image MakeOutline(Image source)
	{
		const int radius = 2;
		if (source.GetFormat() != Image.Format.Rgba8)
		{
			source.Convert(Image.Format.Rgba8);
		}

		int w = source.GetWidth();
		int h = source.GetHeight();
		float[] alpha = new float[w * h];
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				alpha[y * w + x] = source.GetPixel(x, y).A;
			}
		}

		Image result = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				float max = 0f;
				for (int dy = -radius; dy <= radius && max < 1f; dy++)
				{
					int yy = y + dy;
					if (yy < 0 || yy >= h)
					{
						continue;
					}

					for (int dx = -radius; dx <= radius; dx++)
					{
						int xx = x + dx;
						if (xx >= 0 && xx < w && alpha[yy * w + xx] > max)
						{
							max = alpha[yy * w + xx];
						}
					}
				}

				result.SetPixel(x, y, new Color(1f, 1f, 1f, max));
			}
		}

		return result;
	}

	private static bool IsUsable(Texture2D texture)
	{
		try
		{
			return GodotObject.IsInstanceValid(texture) && texture.GetWidth() > 0;
		}
		catch (Exception)
		{
			return false;
		}
	}
}
