using System.Security.Cryptography;
using System.Text;
using VinylRipper.Security;

namespace VinylRipper.Windows;

/// <summary>
/// <see cref="ISecretProtector"/> con DPAPI de Windows en el ámbito del usuario: la clave la guarda Windows,
/// ligada a la cuenta (y a su contraseña), y sólo esa cuenta en este equipo puede descifrar. La entropía
/// propia evita que otro programa que use DPAPI sin ella descifre lo de la app por accidente.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VinylRipper.YouTubeSession.v1");

    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedData) => ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.CurrentUser);
}
