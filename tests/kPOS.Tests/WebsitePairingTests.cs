using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class WebsitePairingTests
{
    // Point KPOS_TEST_SITE at an extracted Windows storefront package.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StorefrontLauncherTracksRegisterAndReservesOnlineOrders(bool manual)
    {
        var site = Environment.GetEnvironmentVariable("KPOS_TEST_SITE");
        if (string.IsNullOrEmpty(site)) Assert.Inconclusive("Requires the companion Windows server package.");
        var root = Directory.CreateTempSubdirectory("paired-register-");
        var folders = new RegisterFolders(Path.Combine(root.FullName,"register"));
        folders.Create();
        string local = Directory.CreateDirectory(Path.Combine(root.FullName,"kPOS")).FullName;
        string home = Directory.CreateDirectory(Path.Combine(root.FullName,"site")).FullName;
        File.WriteAllText(Path.Combine(local,"installation-folder.txt"),folders.Root);
        var app = Path.Combine(folders.Root,"kPOS.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory,"kPOS.exe"),app);
        WebsiteWorker.MarkCompatible(folders,app);
        foreach (var pattern in new[]{"kPOS.dll","kPOS.*.json","*Sqlite*.dll","SQLitePCLRaw*.dll"})
            foreach (var file in Directory.GetFiles(AppContext.BaseDirectory,pattern))
                File.Copy(file,Path.Combine(home,Path.GetFileName(file)),true);
        File.Copy(Path.Combine(AppContext.BaseDirectory,"runtimes","win-x64","native","e_sqlite3.dll"),Path.Combine(home,"e_sqlite3.dll"));

        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        string origin = $"http://127.0.0.1:{port}";
        File.WriteAllText(Path.Combine(home,"settings.json"),JsonSerializer.Serialize(new { port, siteOrigin=origin, smtpAppPassword="test-only" }));
        File.WriteAllText(Path.Combine(home,"products.csv"),"sku,name,container_size,price,inventory\nA,Pale Ale,6 \u00d7 12 oz,99,123\nB,Unmapped,,1,5");
        if(manual) File.WriteAllText(Path.Combine(home,"mapping.csv"),"sku,barcode\nA,000000000101");
        // Replace outbound mail and route the framework-dependent worker to the test installation.
        File.WriteAllText(Path.Combine(home,"isolate.cjs"),"""
            const path=require('node:path'), fs=require('node:fs');
            const requireServer=require('node:module').createRequire(process.argv[1]);
            requireServer('nodemailer').createTransport=()=>({async sendMail(){
              if(fs.existsSync(path.join(__dirname,'fail'))) throw Error('Simulated mail outage');
              fs.appendFileSync(path.join(__dirname,'sent'),'1');
            }});
            process.env.JWT_SECRET=require('node:crypto').randomUUID();
            const token=requireServer('jsonwebtoken').sign({isAdmin:true},process.env.JWT_SECRET,{expiresIn:'5m'});
            fs.writeFileSync(path.join(__dirname,'admin-test'),token);
            const cp=require('node:child_process'), spawn=cp.spawn;
            cp.spawn=(exe,args,options)=>{
              options.env.KPOS_TEST_WORKER_SETTINGS=path.join(process.env.LOCALAPPDATA,'kPOS','installation-folder.txt');
              options.env.DOTNET_ROOT=process.env.DOTNET_ROOT;
              const child=spawn(exe,args,options);
              fs.writeFileSync(path.join(__dirname,'worker.pid'),String(child.pid));
              return child;
            };
            """);
        var start = new ProcessStartInfo(Path.Combine(site,"runtime","node.exe")) {
            UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=home,
            ArgumentList={"--require",Path.Combine(home,"isolate.cjs"),Path.Combine(site,"server","host.cjs"),"--with-kpos"}
        };
        start.Environment["LOCALAPPDATA"]=root.FullName;
        start.Environment["MDL_HOME"]=home;
        using var http = new HttpClient { BaseAddress=new Uri(origin) };
        using var db = new RegisterData(folders.Database,Product.TrainingCatalog);
        var beer=db.FindProduct("101")!;
        var day=db.CurrentBusinessDate();
        db.SaveInventoryEntry(beer.Barcode,day,InventoryEntry.OpeningCount,6);
        db.SetPromotion([beer.Barcode],day,day,true,4.99m);
        using var server=Process.Start(start)!;
        try
        {
            async Task Check(int expected)
            {
                string last = "";
                for (int retry=0;retry<60;retry++)
                {
                    Assert.IsFalse(server.HasExited,"Storefront exited before pairing");
                    try
                    {
                        var catalog=await http.GetFromJsonAsync<JsonElement>("/api/catalog");
                        last=catalog.ToString();
                        var items=catalog.GetProperty("data");
                        if (catalog.GetProperty("linked").GetBoolean() && catalog.GetProperty("mode").GetString()=="ready"
                            && items[0].GetProperty("inventory").GetInt32()==expected)
                        {
                            Assert.AreEqual("4.99",items[0].GetProperty("price").GetString());
                            Assert.AreEqual("11.99",items[0].GetProperty("regularPrice").GetString());
                            Assert.AreEqual(0,items[1].GetProperty("inventory").GetInt32());
                            return;
                        }
                    }
                    catch (HttpRequestException e) { last=e.Message; }
                    await Task.Delay(250);
                }
                Assert.Fail($"Expected {expected} online units. Last response: {last}");
            }
            await Check(6);
            using var changes=await http.GetStreamAsync("/api/changes");
            using var reader=new StreamReader(changes);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            async Task WaitForChange()
            {
                while (await reader.ReadLineAsync(timeout.Token) is string line)
                    if (line=="data: changed") return;
                Assert.Fail("Stream closed before a stock change.");
            }
            await WaitForChange();
            var sale=new Sale();
            sale.Add(db.CheckoutProduct(beer),false);
            var totals=sale.GetTotals(db.TaxRate);
            db.RecordSale(Guid.NewGuid(),DateTimeOffset.Now,sale,totals,new Payment(PaymentMethod.Cash,totals.Total));
            await WaitForChange();
            await Check(5);
            object Order() => new { id=Guid.NewGuid(), pickupName="Test", deliveryOpt="instore",
                items=new[]{new {sku="A",qty=1,price=4.99m}},total=5.13m };
            File.WriteAllText(Path.Combine(home,"fail"),"");
            Assert.AreEqual(503,(int)(await http.PostAsJsonAsync("/api/order",Order())).StatusCode);
            await Check(5);
            File.Delete(Path.Combine(home,"fail"));
            var order=Order();
            for(int i=0;i<2;i++) (await http.PostAsJsonAsync("/api/order",order)).EnsureSuccessStatusCode();
            Assert.AreEqual("1",File.ReadAllText(Path.Combine(home,"sent")));
            await Check(4);
            Assert.AreEqual("Test",db.OnlineOrders(false).Single().Customer);
            Assert.AreEqual(5.13m,db.OnlineOrders(false).Single().Total);
            db.SaveInventoryEntry(beer.Barcode,day,InventoryEntry.Received,3);
            await Check(7);
            var offer = new { name="Sunday Sale", start=day, end=day, fixedPrice=true, value=375,
                items=new[]{new {sku="A", regularCents=1199}} };
            Assert.AreEqual(401,(int)(await http.PostAsJsonAsync("/api/promotions",offer)).StatusCode);
            http.DefaultRequestHeaders.Authorization=new("Bearer",File.ReadAllText(Path.Combine(home,"admin-test")));
            (await http.PostAsJsonAsync("/api/promotions",offer)).EnsureSuccessStatusCode();
            Assert.AreEqual(3.75m,db.CheckoutProduct(beer).UnitPrice);
            var updated=await http.GetFromJsonAsync<JsonElement>("/api/catalog");
            Assert.AreEqual("Sunday Sale",updated.GetProperty("data")[0].GetProperty("saleName").GetString());
            Assert.AreEqual("3.75",updated.GetProperty("data")[0].GetProperty("price").GetString());
            var details=await http.GetFromJsonAsync<JsonElement>("/api/register-product?sku=A");
            Assert.AreEqual(8L,details.GetProperty("inventory").GetInt64());
            var edit=new {sku="A",version=details.GetProperty("version").GetString(),name="New Ale",category="Beer",brand="Alpine",type="IPA",
                price="12.75",inventory=12,container_size="12 oz",pack_size="6",image=""};
            (await http.PostAsJsonAsync("/api/update-product",edit)).EnsureSuccessStatusCode();
            Assert.AreEqual(409,(int)(await http.PostAsJsonAsync("/api/update-product",edit)).StatusCode);
            var row=(await http.GetFromJsonAsync<JsonElement>("/api/catalog")).GetProperty("data")[0];
            Assert.AreEqual("Alpine",row.GetProperty("brand").GetString());
            Assert.AreEqual("IPA",row.GetProperty("type").GetString());
            Assert.IsFalse(row.TryGetProperty("barcode",out _));
            Assert.AreEqual("New Ale",row.GetProperty("name").GetString());
            Assert.AreEqual("3.75",row.GetProperty("price").GetString());
            Assert.AreEqual(11L,row.GetProperty("inventory").GetInt64());
            Assert.AreEqual(12.75m,db.FindProduct(beer.Barcode)!.UnitPrice);
            var promo=details.GetProperty("offers")[0];
            using var cancel=new HttpRequestMessage(HttpMethod.Delete,"/api/promotions")
                {Content=JsonContent.Create(new {sku="A",offer=promo})};
            (await http.SendAsync(cancel)).EnsureSuccessStatusCode();
            Assert.AreEqual(0,db.CurrentPromotions().Count);
        }
        finally
        {
            var pidFile=Path.Combine(home,"worker.pid");
            using var worker=File.Exists(pidFile) ? Process.GetProcessesByName("kPOS-Website")
                .FirstOrDefault(p=>p.Id==int.Parse(File.ReadAllText(pidFile))) : null;
            if(!server.HasExited) server.Kill();
            await server.WaitForExitAsync();
            if(worker is not null) await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            db.Dispose();
            root.Delete(true);
        }
    }
}
