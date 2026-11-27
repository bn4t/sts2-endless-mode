using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace EndlessMode;

/// <summary>A small draggable, collapsible settings panel on the character select screen.</summary>
internal static class EndlessConfigUi
{
	private const string PanelName = "EndlessModeConfigPanel";
	private static readonly Dictionary<(bool Checked, bool Disabled), ImageTexture> CheckBoxIcons = new();
	private static PanelContainer? _dragging;
	private static Vector2 _dragOffset;
	private static bool _collapsed;

	internal static void CharacterSelectReadyPostfix(NCharacterSelectScreen __instance)
	{
		try
		{
			Install(__instance);
		}
		catch (Exception ex)
		{
			Log.Warn($"[{ModInfo.Id}] Config panel failed to build: {ex}");
		}
	}

	private static void Install(NCharacterSelectScreen screen)
	{
		foreach (Node child in screen.GetChildren())
		{
			if (child.Name == PanelName)
			{
				screen.RemoveChild(child);
				child.QueueFree();
			}
		}

		bool canEdit = CanEdit(screen);
		EndlessSettings settings = EndlessConfig.LocalSettings;

		PanelContainer panel = new()
		{
			Name = PanelName,
			MouseFilter = Control.MouseFilterEnum.Stop,
			ZIndex = 350,
			CustomMinimumSize = new Vector2(500f, 0f),
		};
		StyleBoxFlat style = new()
		{
			BgColor = new Color(0.04f, 0.055f, 0.075f, 0.8f),
			BorderColor = new Color(0.86f, 0.68f, 0.28f, 0.7f),
		};
		style.SetBorderWidthAll(2);
		style.SetCornerRadiusAll(6);
		panel.AddThemeStyleboxOverride("panel", style);
		ConnectDrag(panel, panel);

		MarginContainer margin = new() { MouseFilter = Control.MouseFilterEnum.Pass };
		margin.AddThemeConstantOverride("margin_left", 14);
		margin.AddThemeConstantOverride("margin_top", 10);
		margin.AddThemeConstantOverride("margin_right", 14);
		margin.AddThemeConstantOverride("margin_bottom", 10);
		panel.AddChild(margin);

		VBoxContainer stack = new() { MouseFilter = Control.MouseFilterEnum.Pass };
		stack.AddThemeConstantOverride("separation", 5);
		margin.AddChild(stack);

		HBoxContainer header = new() { MouseFilter = Control.MouseFilterEnum.Pass };
		Label title = MakeLabel(Text("ENDLESS_MODE.config.title", "Endless Mode Config"), 19, new Color(0.95f, 0.78f, 0.22f));
		title.MouseFilter = Control.MouseFilterEnum.Stop;
		title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		ConnectDrag(title, panel);
		header.AddChild(title);
		Button toggle = new() { Text = _collapsed ? "+" : "–", Flat = true, FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(28f, 28f) };
		header.AddChild(toggle);
		stack.AddChild(header);

		VBoxContainer body = new() { MouseFilter = Control.MouseFilterEnum.Pass, Visible = !_collapsed };
		body.AddThemeConstantOverride("separation", 5);
		stack.AddChild(body);
		toggle.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
		{
			_collapsed = !_collapsed;
			body.Visible = !_collapsed;
			toggle.Text = _collapsed ? "+" : "–";
			panel.ResetSize();
		}));

		string note = Text("ENDLESS_MODE.config.note", "Applies to future endless loops. In multiplayer the host's settings are used.");
		if (!canEdit)
		{
			note = Text("ENDLESS_MODE.config.note_client", "You are not the host: the host's settings will be used.");
		}

		Label noteLabel = MakeLabel(note, 13, new Color(0.92f, 0.88f, 0.76f, 0.9f));
		noteLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		noteLabel.CustomMinimumSize = new Vector2(470f, 0f);
		body.AddChild(noteLabel);

		body.AddChild(SliderRow(Text("ENDLESS_MODE.config.plague_spear", "Plague Spear bonus"), settings.SpearPercent, EndlessConfig.SetSpearPercent, canEdit));
		body.AddChild(SliderRow(Text("ENDLESS_MODE.config.plague_shield", "Plague Shield bonus"), settings.ShieldPercent, EndlessConfig.SetShieldPercent, canEdit));
		body.AddChild(RewardToggle(EndlessOptionalReward.MimicInfestation, Text("ENDLESS_MODE.config.mimic", "Grant Mimic Infestation"), settings, canEdit));
		body.AddChild(RewardToggle(EndlessOptionalReward.TimeMaze, Text("ENDLESS_MODE.config.time_maze", "Grant Time Maze"), settings, canEdit));
		body.AddChild(RewardToggle(EndlessOptionalReward.Muzzle, Text("ENDLESS_MODE.config.muzzle", "Grant Muzzle"), settings, canEdit));
		body.AddChild(RewardToggle(EndlessOptionalReward.HorribleTrophy, Text("ENDLESS_MODE.config.horrible_trophy", "Grant Horrible Trophy"), settings, canEdit));

		screen.AddChild(panel);
		screen.MoveChild(panel, screen.GetChildCount() - 1);
		Vector2 viewport = panel.GetViewportRect().Size;
		panel.Position = new Vector2(Math.Max(24f, viewport.X - 524f), 128f);
	}

	private static HBoxContainer SliderRow(string labelText, int percent, Action<int> onChanged, bool canEdit)
	{
		HBoxContainer row = new() { MouseFilter = Control.MouseFilterEnum.Pass };
		row.AddThemeConstantOverride("separation", 10);

		Label label = MakeLabel(labelText, 15, new Color(0.95f, 0.93f, 0.84f));
		label.CustomMinimumSize = new Vector2(150f, 28f);
		row.AddChild(label);

		HSlider slider = new()
		{
			MinValue = EndlessSettings.MinPercent,
			MaxValue = EndlessSettings.MaxPercent,
			Step = EndlessSettings.PercentStep,
			Value = percent,
			Editable = canEdit,
			CustomMinimumSize = new Vector2(230f, 28f),
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			MouseFilter = canEdit ? Control.MouseFilterEnum.Stop : Control.MouseFilterEnum.Ignore,
			FocusMode = canEdit ? Control.FocusModeEnum.All : Control.FocusModeEnum.None,
			TooltipText = Text("ENDLESS_MODE.config.plague_tooltip", "Extra enemy strength per completed loop. 0% keeps loops without extra scaling."),
			Modulate = canEdit ? Colors.White : new Color(0.68f, 0.68f, 0.68f, 0.8f),
		};
		row.AddChild(slider);

		Label value = MakeLabel(percent + "%", 15, new Color(0.95f, 0.78f, 0.22f));
		value.HorizontalAlignment = HorizontalAlignment.Right;
		value.CustomMinimumSize = new Vector2(56f, 28f);
		row.AddChild(value);

		slider.Connect(Godot.Range.SignalName.ValueChanged, Callable.From<double>(raw =>
		{
			int next = EndlessSettings.ClampPercent((int)Math.Round(raw, MidpointRounding.AwayFromZero));
			value.Text = next + "%";
			if (canEdit)
			{
				onChanged(next);
			}
		}));
		return row;
	}

	private static CheckBox RewardToggle(EndlessOptionalReward reward, string labelText, EndlessSettings settings, bool canEdit)
	{
		CheckBox box = new()
		{
			Text = labelText,
			ButtonPressed = settings.IsRewardEnabled(reward),
			Disabled = !canEdit,
			MouseFilter = Control.MouseFilterEnum.Stop,
			FocusMode = canEdit ? Control.FocusModeEnum.All : Control.FocusModeEnum.None,
			CustomMinimumSize = new Vector2(360f, 28f),
			TooltipText = Text("ENDLESS_MODE.config.tooltip", "When disabled, future loops do not grant this relic."),
		};
		ApplyFont(box);
		box.AddThemeFontSizeOverride("font_size", 15);
		box.AddThemeColorOverride("font_color", new Color(0.95f, 0.93f, 0.84f));
		try
		{
			box.AddThemeIconOverride("checked", CheckIcon(true, false));
			box.AddThemeIconOverride("unchecked", CheckIcon(false, false));
			box.AddThemeIconOverride("checked_disabled", CheckIcon(true, true));
			box.AddThemeIconOverride("unchecked_disabled", CheckIcon(false, true));
			foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
			{
				box.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[{ModInfo.Id}] Checkbox styling failed: {ex.Message}");
		}

		box.Connect(BaseButton.SignalName.Toggled, Callable.From<bool>(enabled =>
		{
			if (canEdit)
			{
				EndlessConfig.SetRewardEnabled(reward, enabled);
			}
		}));
		return box;
	}

	private static ImageTexture CheckIcon(bool isChecked, bool isDisabled)
	{
		if (CheckBoxIcons.TryGetValue((isChecked, isDisabled), out ImageTexture? cached) && GodotObject.IsInstanceValid(cached))
		{
			return cached;
		}

		const int size = 22, border = 2, inset = 5;
		float a = isDisabled ? 0.45f : 1f;
		Color edge = new(0.88f, 0.86f, 0.78f, 0.95f * a);
		Color fill = new(0f, 0f, 0f, 0.4f * a);
		Color mark = new(0.95f, 0.78f, 0.22f, a);
		Image image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
		for (int y = 0; y < size; y++)
		{
			for (int x = 0; x < size; x++)
			{
				bool isEdge = x < border || y < border || x >= size - border || y >= size - border;
				bool isMark = isChecked && x >= inset && y >= inset && x < size - inset && y < size - inset;
				image.SetPixel(x, y, isEdge ? edge : isMark ? mark : fill);
			}
		}

		ImageTexture texture = ImageTexture.CreateFromImage(image);
		CheckBoxIcons[(isChecked, isDisabled)] = texture;
		return texture;
	}

	private static Label MakeLabel(string text, int fontSize, Color color)
	{
		MegaLabel label = new() { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore, AutoSizeEnabled = false };
		ApplyFont(label);
		label.AddThemeFontSizeOverride("font_size", fontSize);
		label.AddThemeColorOverride("font_color", color);
		label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.72f));
		label.AddThemeConstantOverride("outline_size", 2);
		return label;
	}

	private static void ApplyFont(Control control)
	{
		try
		{
			if (control.GetThemeDefaultFont() is { } font)
			{
				control.AddThemeFontOverride("font", font);
			}

			FontControlUtils.ApplyLocaleFontSubstitution(control, FontType.Regular, "font");
		}
		catch (Exception ex)
		{
			Log.Warn($"[{ModInfo.Id}] Font setup failed: {ex.Message}");
		}
	}

	private static void ConnectDrag(Control handle, PanelContainer panel)
	{
		handle.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(input =>
		{
			if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
			{
				if (button.Pressed)
				{
					_dragging = panel;
					_dragOffset = panel.GetGlobalMousePosition() - panel.GlobalPosition;
					panel.GetViewport().SetInputAsHandled();
				}
				else if (ReferenceEquals(_dragging, panel))
				{
					_dragging = null;
					panel.GetViewport().SetInputAsHandled();
				}
			}
			else if (input is InputEventMouseMotion && ReferenceEquals(_dragging, panel) && GodotObject.IsInstanceValid(panel))
			{
				Vector2 viewport = panel.GetViewportRect().Size;
				Vector2 target = panel.GetGlobalMousePosition() - _dragOffset;
				panel.GlobalPosition = new Vector2(
					Math.Clamp(target.X, 0f, Math.Max(0f, viewport.X - panel.Size.X)),
					Math.Clamp(target.Y, 0f, Math.Max(0f, viewport.Y - panel.Size.Y)));
				panel.GetViewport().SetInputAsHandled();
			}
		}));
	}

	internal static string Text(string key, string fallback)
	{
		try
		{
			return LocString.Exists("events", key) ? new LocString("events", key).GetFormattedText() : fallback;
		}
		catch
		{
			return fallback;
		}
	}

	private static bool CanEdit(NCharacterSelectScreen screen)
	{
		try
		{
			return screen.Lobby?.NetService?.Type != NetGameType.Client;
		}
		catch
		{
			return true;
		}
	}
}
