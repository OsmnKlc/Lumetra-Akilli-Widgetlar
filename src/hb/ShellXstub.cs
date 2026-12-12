using System.Drawing;
// Stub for IconFixTest.exe only (real ShellX lives in HizliBaslatici.cs).
static class ShellX
{
    public static Bitmap GetImage(string parsingName, int size, bool thumb) { return null; }
}

class TWebClient : System.Net.WebClient
{
    public int TimeoutMs = 9000;
    protected override System.Net.WebRequest GetWebRequest(System.Uri address)
    {
        System.Net.WebRequest r = base.GetWebRequest(address);
        if (r != null) r.Timeout = TimeoutMs;
        System.Net.HttpWebRequest h = r as System.Net.HttpWebRequest; if (h != null) h.ReadWriteTimeout = TimeoutMs;
        return r;
    }
}
