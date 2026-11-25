using WcsDemo.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("WcsDatabase")
    ?? throw new InvalidOperationException("缺少连接串 ConnectionStrings:WcsDatabase");

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddWcsInfrastructure(connectionString);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
