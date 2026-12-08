using System;
using System.Security.Cryptography;
using System.Text;

namespace XpIntrusion.Core.Alarms
{
    /// <summary>
    /// A name-based id (RFC 4122 version 5: SHA-1 of a namespace id and a name), the way XProtect Access
    /// makes the ids of its event categories: a built-in category's from an empty namespace and its key
    /// ("BuiltInEventTypeCategories.Alarm"), a plugin's from the plugin's id and the category's own id.
    /// Alarm definitions name the category they are triggered by with that id.
    /// </summary>
    public static class NameBasedGuid
    {
        public static Guid Create(Guid namespaceId, string name)
        {
            if (name is null) throw new ArgumentNullException(nameof(name));

            byte[] space = namespaceId.ToByteArray();
            SwapByteOrder(space);
            byte[] text = Encoding.UTF8.GetBytes(name);
            byte[] hash;
            using (SHA1 sha1 = SHA1.Create())
            {
                sha1.TransformBlock(space, 0, space.Length, null, 0);
                sha1.TransformFinalBlock(text, 0, text.Length);
                hash = sha1.Hash;
            }

            var id = new byte[16];
            Array.Copy(hash, id, 16);
            id[6] = (byte)((id[6] & 0x0F) | 0x50);
            id[8] = (byte)((id[8] & 0x3F) | 0x80);
            SwapByteOrder(id);
            return new Guid(id);
        }

        /// <summary>Between the byte order a Guid keeps and the network order the standard hashes.</summary>
        private static void SwapByteOrder(byte[] b)
        {
            Swap(b, 0, 3);
            Swap(b, 1, 2);
            Swap(b, 4, 5);
            Swap(b, 6, 7);
        }

        private static void Swap(byte[] b, int i, int j)
        {
            byte t = b[i];
            b[i] = b[j];
            b[j] = t;
        }
    }
}
