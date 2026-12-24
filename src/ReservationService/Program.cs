using Auth;
using Microsoft.EntityFrameworkCore;
using ReservationService.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddDbContext<ReservationDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

builder.Services.AddJwtAuth(builder.Configuration);

var app = builder.Build();

DbInitializer.Initialize(app.Services);

app.MapGet("/manage/health", () => Results.Ok()).AllowAnonymous();
app.MapControllers();

app.Run();