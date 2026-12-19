using HarmonyLib;
using System;
using System.Reflection;

namespace SinmaiAssist.Utils;

internal class CipherAES
{
    private static readonly Type CipherAesType = AccessTools.TypeByName("Net.CipherAES") ?? AccessTools.TypeByName("CipherAES");
    private static readonly MethodInfo EncryptMethod = CipherAesType?.GetMethod("Encrypt", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly MethodInfo DecryptMethod = CipherAesType?.GetMethod("Decrypt", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

    public static byte[] Encrypt(byte[] data)
    {
        if (EncryptMethod == null) throw new MissingMethodException("Net.CipherAES", "Encrypt");
        return (byte[])EncryptMethod.Invoke(null, new object[] { data });
    }

    public static byte[] Decrypt(byte[] encryptData)
    {
        if (DecryptMethod == null) throw new MissingMethodException("Net.CipherAES", "Decrypt");
        return (byte[])DecryptMethod.Invoke(null, new object[] { encryptData });
    }
}