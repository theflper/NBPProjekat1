using TerenSimulatorApi.Services;

var builder = WebApplication.CreateBuilder(args);

// Registracija servisa
builder.Services.AddControllers();

// Registrujemo tvoje custom servise za Redis i Neo4j
builder.Services.AddSingleton<RedisService>();
builder.Services.AddSingleton<INeo4jService, Neo4jService>();

var app = builder.Build();

// Uključujemo statičke fajlove (omogućava učitavanje index.html iz wwwroot foldera)
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthorization();
app.MapControllers();

app.Run();