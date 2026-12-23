using System.Text;
using System;
using System.IO;
using System.Security.Cryptography;

namespace YanK
{
	public static class GuidUtility
	{
		static readonly char[] TrimChars = new[] { '\uFEFF', '\r', '\n', '\0', ' ', '\t' };

		public static string ExtractGuidFromMeta(byte[] meta)
		{
			if (meta == null || meta.Length == 0) return null;
			string text = Encoding.UTF8.GetString(meta);
			string[] lines = text.Split('\n');
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i].Trim(TrimChars);
				if (line.StartsWith("guid:"))
				{
					string value = line.Substring(5).Trim(TrimChars);
					if (IsValidGuid(value)) return value;
				}
			}
			return null;
		}

		public static string NormalizePathname(byte[] bytes)
		{
			if (bytes == null || bytes.Length == 0) return string.Empty;
			string text = Encoding.UTF8.GetString(bytes);
			string[] lines = text.Split('\n');
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i].Trim(TrimChars);
				if (line.Length > 0) return line;
			}
			return string.Empty;
		}

		public static bool MetaDeclaresFolder(byte[] meta)
		{
			if (meta == null || meta.Length == 0) return false;
			string text = Encoding.UTF8.GetString(meta);
			string[] lines = text.Split('\n');
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i].Trim(TrimChars);
				if (line.Equals("folderAsset: yes", System.StringComparison.OrdinalIgnoreCase))
					return true;
			}
			return false;
		}

		public static bool IsValidGuid(string s)
		{
			if (string.IsNullOrEmpty(s) || s.Length != 32) return false;
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
				if (!ok) return false;
			}
			return true;
		}

		/// <summary>What a file that Unity does not import is filed under in a package. No .meta has it.</summary>
		public static string ArchiveGuidFor(string path) => GuidFromText("YSP file " + path);

		/// <summary>The GUID in the .meta such a file gets in a package if it has none.</summary>
		public static string StandInGuidFor(string path) => GuidFromText("YSP meta " + path);

		public static byte[] MakeMeta(string guid) => Encoding.UTF8.GetBytes("fileFormatVersion: 2\nguid: " + guid + "\n");

		private static string GuidFromText(string text)
		{
			using (MD5 md5 = MD5.Create())
				return BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", string.Empty).ToLowerInvariant();
		}

		public static string ComputeSha256(byte[] bytes)
		{
			using (SHA256 sha = FastSha256.Create())
				return Convert.ToBase64String(sha.ComputeHash(bytes ?? Array.Empty<byte>()));
		}

		public static string ComputeSha256(Stream stream)
		{
			if (stream == null) throw new ArgumentNullException(nameof(stream));
			using (SHA256 sha = FastSha256.Create())
			{
				// ComputeHash(Stream) hashes 4 KB at a time; larger blocks keep native calls few.
				byte[] buffer = new byte[64 * 1024];
				int read;
				while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
					sha.TransformBlock(buffer, 0, read, null, 0);
				sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
				return Convert.ToBase64String(sha.Hash);
			}
		}
	}
}
