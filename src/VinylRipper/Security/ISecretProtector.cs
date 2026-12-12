using System.Security.Cryptography;

namespace VinylRipper.Security;

/// <summary>
/// Cifra secretos que guarda la app (la sesión de YouTube). Cada plataforma pone el suyo: en Windows, DPAPI
/// ligado al usuario (<c>DpapiSecretProtector</c>), que sólo esa cuenta de Windows en ese equipo puede descifrar.
/// </summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);

    /// <exception cref="CryptographicException">Si no se puede descifrar (de otro usuario o equipo, o dañado).</exception>
    byte[] Unprotect(byte[] protectedData);
}
