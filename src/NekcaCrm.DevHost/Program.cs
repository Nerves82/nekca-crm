using NekcaCrm.Core;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;
using NekcaCrm.DevHost;
using NekcaCrm.UI.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
// One shared fake data set for the preview; each browser tab gets its own session (screen, acting staff member).
builder.Services.AddSingleton<ICrmStore>(new InMemoryCrmStore(TimeProvider.System, FakeCrmData.Generate(DateTimeOffset.Now)));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new HostInfo("preview"));
builder.Services.AddScoped<CrmSession>();

var app = builder.Build();
app.UseStaticFiles();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<HostPage>().AddInteractiveServerRenderMode();
app.Run();
