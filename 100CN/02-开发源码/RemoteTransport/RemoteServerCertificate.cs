#nullable enable
using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CN100.Transport;

public static class RemoteServerCertificate
{
    // Schannel cannot use the ephemeral key returned by CreateFromPemFile.
    // Import through the current user's temporary key store on Windows. The
    // certificate is unchanged and the caller still owns its lifetime.
    public static X509Certificate2 Load(string certificatePath,string privateKeyPath)
    {
        var pem=X509Certificate2.CreateFromPemFile(certificatePath,privateKeyPath);
        if(!OperatingSystem.IsWindows())return pem;
        using(pem) {
            byte[] pfx=pem.Export(X509ContentType.Pkcs12);
            try {return X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.DefaultKeySet);}
            finally {CryptographicOperations.ZeroMemory(pfx);}
        }
    }
}
