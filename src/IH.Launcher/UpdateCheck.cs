using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace IH.Launcher;

internal static class UpdateCheck
{
    public static async Task<int> Run(string folder)
    {
        Directory.CreateDirectory(folder);
        string result=Path.Combine(folder,"result.txt");
        try
        {
            using var handler=new Feed();
            using var http=new HttpClient(handler);
            var install=new GameInstallation(folder,Path.Combine(folder,"mods"));
            var progress=new Progress<string>();
            const string version="build-200";
            if(await install.Latest(http)!=version) throw new Exception("Version check failed");
            await install.Install(http,version,progress);
            if(install.InstalledVersion!=version) throw new Exception("First install failed");

            handler.Version="build-201";
            byte[] next=Feed.Bundle(handler.Version);
            var partial=Path.Combine(folder,"versions","kyzua",handler.Version+".zip.part");
            File.WriteAllBytes(partial,next[..31]);
            await install.Install(http,handler.Version,progress);
            if(handler.Offset!=31 || install.InstalledVersion!=handler.Version || File.Exists(partial))
                throw new Exception("Resume failed");

            handler.Version="build-202";
            handler.BadArchive=true;
            try { await install.Install(http,handler.Version,progress); }
            catch(InvalidDataException)
            {
                if(install.InstalledVersion!="build-201") throw new Exception("Installed game was lost");
                handler.Offline=true;
                if(await install.Latest(http)!=null || install.InstalledVersion!="build-201")
                    throw new Exception("Offline fallback failed");
                File.WriteAllText(result,"PASS first install, resume, bad archive, offline fallback");
                return 0;
            }
            throw new Exception("Invalid archive was installed");
        }
        catch(Exception error)
        {
            File.WriteAllText(result,error.ToString());
            return 1;
        }
    }

    private sealed class Feed:HttpMessageHandler
    {
        public string Version="build-200";
        public long Offset;
        public bool BadArchive,Offline;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            if(Offline) throw new HttpRequestException("Offline");
            if(request.RequestUri!.AbsolutePath.EndsWith("/version.txt",StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Version)});
            byte[] data=BadArchive ? new byte[]{0,7,42} : Bundle(Version);
            Offset=request.Headers.Range?.Ranges.Single().From ?? 0;
            var response=new HttpResponseMessage(Offset==0?HttpStatusCode.OK:HttpStatusCode.PartialContent)
                {Content=new ByteArrayContent(data[(int)Offset..])};
            if(Offset>0) response.Content.Headers.ContentRange=new ContentRangeHeaderValue(Offset,data.Length-1,data.Length);
            return Task.FromResult(response);
        }

        public static byte[] Bundle(string version)
        {
            using var output=new MemoryStream();
            using(var zip=new ZipArchive(output,ZipArchiveMode.Create,leaveOpen:true))
            {
                Entry("version.txt",version);
                Entry("InfiniteHorizons.exe","test executable");
                Entry("data_IH.Client_windows_x86_64/IH.Client.dll","test library");
                void Entry(string path,string value)
                {
                    using var entry=zip.CreateEntry(path).Open();
                    entry.Write(Encoding.UTF8.GetBytes(value));
                }
            }
            return output.ToArray();
        }
    }
}
