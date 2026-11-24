using Microsoft.Extensions.Hosting;
using WcsDemo.DeviceSimulator;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDeviceSimulator(builder.Configuration);

var host = builder.Build();
await host.RunAsync();
