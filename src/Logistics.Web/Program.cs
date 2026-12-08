using System.ComponentModel.DataAnnotations;
using Logistics.Core.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Typed settings. The host refuses to start if the database connection string is missing.
// The value comes from the environment (ConnectionStrings__Default), never from source code.
builder.Services
    .AddOptions<DatabaseSettings>()
    .Bind(builder.Configuration.GetSection("ConnectionStrings"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

var connectionString = builder.Configuration.GetConnectionString("Default");

builder.Services.AddDbContext<LogisticsDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddHealthChecks();

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

// P00 contracts. Unchanged.
app.MapHealthChecks("/health/live");
app.MapGet("/api/v1/platform", () => TypedResults.Ok(new
{
    product = "Transport & Logistics Management",
    phase = "P00",
    profile = "foundation",
    version = typeof(Program).Assembly.GetName().Version?.ToString(3)
}));

app.Run();

public sealed class DatabaseSettings
{
    [Required(AllowEmptyStrings = false)]
    public string Default { get; set; } = "";
}

// Lets the test project start the application.
public partial class Program { }
