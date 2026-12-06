using System.Security.Cryptography;
using System.Text.Json;

namespace Cysa.Launcher;

internal static class SystemStartupTest
{
    public static async Task Run(string root,string package,string report)
    {
        var instance=new Instance(root,package);
        instance.Log=Console.WriteLine;
        var secrets=SHA256.HashData(File.ReadAllBytes(Path.Combine(instance.Repo,"infra/.env")));
        try
        {
            instance.Seed();
            await instance.StartAll();
            await instance.Verify();
            var first=instance.RunningServices();
            foreach(var name in new[]{"Cysa.Evaluaciones.Api","Cysa.Decisiones.Api","Cysa.Web.Api","Operacion S2"})
                if(!first.ContainsKey(name))throw new Exception("Servicio no iniciado: "+name);
            if (instance.ControllerIdle && first.ContainsKey("Controlador S2"))
                throw new Exception("El controlador generó estados antes de cargar datos de práctica.");
            if (instance.WebUrl != instance.PanelUrl || instance.OperationUrl != instance.PanelUrl)
                throw new Exception("Panel, Swagger y APIs deben compartir el mismo puerto de entrada.");
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false});
            var panel=await client.GetStringAsync(instance.PanelUrl);
            if(!panel.Contains("data-tab=\"configuraciones\"") || !panel.Contains("data-tab=\"planes\"") || panel.Contains("Swagger (Web III)"))
                throw new Exception("El panel de Proyecto de Sistemas no integra sus módulos.");
            if(!(await client.GetStringAsync(instance.PanelUrl+"/demo")).Contains("Laboratorio Web III"))
                throw new Exception("Falta la interfaz de Web III en el puerto unificado.");
            using (var response = await client.GetAsync(instance.PanelUrl + "/proyecto"))
            {
                if((int)response.StatusCode is <300 or >=400 || response.Headers.Location?.AbsoluteUri!=instance.PanelUrl+"/?modulo=configuraciones&volver=1")
                    throw new Exception("La entrada /proyecto no dirige al módulo de configuraciones del panel.");
            }
            using var config=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(instance.Repo,"panel/config.json")));
            if(config.RootElement.GetProperty("webApiBase").GetString()!=instance.PanelUrl || config.RootElement.GetProperty("operacionBase").GetString()!=instance.PanelUrl)
                throw new Exception("Los botones no apuntan al puerto unificado.");
            foreach(var url in new[]{instance.PanelUrl+"/api/proyecto/configuraciones",instance.PanelUrl+"/api/operacion/planes",instance.PanelUrl+"/api/operacion/estados",instance.PanelUrl+"/api/conteos"})
            {
                using var response=await client.GetAsync(url);
                if(response.StatusCode!=System.Net.HttpStatusCode.Unauthorized)
                    throw new Exception("La ruta unificada no exige autenticación: "+url);
            }
            using var swagger=await client.GetAsync(instance.PanelUrl+"/swagger/index.html");
            swagger.EnsureSuccessStatusCode();
            await instance.StartAll();
            var second=instance.RunningServices();
            if(first.Count!=second.Count || first.Any(p=>!second.TryGetValue(p.Key,out var id) || id!=p.Value))
                throw new Exception("El segundo arranque duplicó procesos");
            if(!secrets.SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(instance.Repo,"infra/.env")))))
                throw new Exception("Cambió la configuración privada");
            await instance.StopAll();
            if(instance.RunningServices().Count!=0 || new[]{instance.Ports.Panel,instance.Ports.Evaluation,instance.Ports.Decision,instance.Ports.Operation}
                    .Any(port=>!Instance.IsFree(port)))
                throw new Exception("No se cerraron los servicios propios");
            await File.WriteAllTextAsync(report,"PASS: arranque completo, enlaces correctos, segundo arranque sin duplicados, configuración privada conservada y cierre conjunto sin procesos propios restantes.");
        }
        catch(Exception error){await File.WriteAllTextAsync(report,"FAIL: "+error);Environment.ExitCode=1;}
        finally{await instance.StopAll();}
    }
}
