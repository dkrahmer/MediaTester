using System.Drawing;
using System.Windows.Forms;

namespace KrahmerSoft.MediaTesterGui
{
	/// <summary>
	/// A minimal message dialog whose buttons carry the localized captions.
	/// It replaces the old user32 hook that patched the captions of the operating
	/// system message box, which was unreliable and needed an assembly-wide
	/// unmanaged-code permission.
	/// </summary>
	internal static class LocalizedMessageBox
	{
		public static DialogResult Show(IWin32Window owner, string text, string title,
			MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
		{
			using (var dialog = new MessageDialog(text, title, buttons, icon))
			{
				return owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
			}
		}

		private sealed class MessageDialog : Form
		{
			private const int ContentPadding = 16;
			private const int IconSize = 32;
			private const int IconGap = 12;
			private const int MaxTextWidth = 520;
			private const int MinTextWidth = 220;
			private const int ButtonWidth = 96;
			private const int ButtonHeight = 27;
			private const int ButtonGap = 8;

			public MessageDialog(string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
			{
				Text = title;
				FormBorderStyle = FormBorderStyle.FixedDialog;
				StartPosition = FormStartPosition.CenterParent;
				ShowInTaskbar = false;
				MinimizeBox = false;
				MaximizeBox = false;
				AutoScaleMode = AutoScaleMode.Font;
				Font = SystemFonts.MessageBoxFont ?? Font;
				AccessibleRole = AccessibleRole.Dialog;

				string message = text ?? string.Empty;
				bool hasIcon = icon != MessageBoxIcon.None;
				int textLeft = ContentPadding + (hasIcon ? IconSize + IconGap : 0);
				int availableWidth = MaxTextWidth - (textLeft - ContentPadding);

				Size textSize = MeasureText(message, availableWidth, out int usedWidth);
				int textWidth = System.Math.Max(usedWidth, MinTextWidth);

				if (hasIcon)
				{
					Controls.Add(new PictureBox
					{
						Image = GetIcon(icon).ToBitmap(),
						SizeMode = PictureBoxSizeMode.StretchImage,
						Size = new Size(IconSize, IconSize),
						Location = new Point(ContentPadding, ContentPadding + 2),
						AccessibleRole = AccessibleRole.Graphic
					});
				}

				Controls.Add(new Label
				{
					AutoSize = false,
					Bounds = new Rectangle(textLeft, ContentPadding, textWidth, textSize.Height),
					Text = message,
					AccessibleName = title
				});

				Button[] dialogButtons = CreateButtons(buttons);
				int buttonsWidth = dialogButtons.Length * ButtonWidth + (dialogButtons.Length - 1) * ButtonGap;
				int buttonsTop = ContentPadding + textSize.Height + ContentPadding;
				int formWidth = System.Math.Max(textLeft + textWidth + ContentPadding, buttonsWidth + 2 * ContentPadding);

				int buttonLeft = formWidth - ContentPadding - buttonsWidth;
				for (int i = 0; i < dialogButtons.Length; i++)
				{
					dialogButtons[i].Location = new Point(buttonLeft + i * (ButtonWidth + ButtonGap), buttonsTop);
					Controls.Add(dialogButtons[i]);
				}

				ClientSize = new Size(formWidth, buttonsTop + ButtonHeight + ContentPadding);

				if (dialogButtons.Length > 1 && dialogButtons[0].DialogResult == DialogResult.Yes)
				{
					AcceptButton = dialogButtons[0];
					CancelButton = dialogButtons[1];
				}
				else
				{
					// A single button also answers Escape, like a message box with OK.
					AcceptButton = dialogButtons[0];
					CancelButton = dialogButtons[0];
				}
			}

			private static Size MeasureText(string text, int maxWidth, out int usedWidth)
			{
				Size unwrapped = TextRenderer.MeasureText(text, SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont,
					new Size(10000, 10000), TextFormatFlags.NoPadding);
				int width = System.Math.Min(unwrapped.Width + 2, maxWidth);
				Size wrapped = TextRenderer.MeasureText(text, SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont,
					new Size(width, 10000), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
				usedWidth = System.Math.Min(wrapped.Width + 2, maxWidth);
				return new Size(usedWidth, wrapped.Height);
			}

			private static Button[] CreateButtons(MessageBoxButtons buttons)
			{
				switch (buttons)
				{
					case MessageBoxButtons.YesNo:
						return new[]
						{
							CreateButton(Strings.ButtonYes, DialogResult.Yes),
							CreateButton(Strings.ButtonNo, DialogResult.No)
						};
					case MessageBoxButtons.YesNoCancel:
						return new[]
						{
							CreateButton(Strings.ButtonYes, DialogResult.Yes),
							CreateButton(Strings.ButtonNo, DialogResult.No),
							CreateButton(Strings.ButtonCancel, DialogResult.Cancel)
						};
					default:
						return new[] { CreateButton(Strings.ButtonOk, DialogResult.OK) };
				}
			}

			private static Button CreateButton(string text, DialogResult dialogResult)
			{
				return new Button
				{
					Text = text,
					DialogResult = dialogResult,
					Size = new Size(ButtonWidth, ButtonHeight),
					AccessibleName = text
				};
			}

			private static System.Drawing.Icon GetIcon(MessageBoxIcon icon)
			{
				switch (icon)
				{
					case MessageBoxIcon.Warning:
						return SystemIcons.Warning;
					case MessageBoxIcon.Error:
						return SystemIcons.Error;
					case MessageBoxIcon.Question:
						return SystemIcons.Question;
					default:
						return SystemIcons.Information;
				}
			}
		}
	}
}
