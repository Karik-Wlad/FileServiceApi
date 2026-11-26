using Amazon.Runtime;
using Amazon.S3;
using FileServiceApi;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Увеличиваем лимиты для загрузки больших файлов (до 50 МБ)
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 52428800; // 50 МБ в байтах
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 52428800; // 50 МБ в байтах
});

// Настройка для облака: берем порт из переменной окружения (для Render), либо 8080 по умолчанию
var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://*:{port}");

// Подключаем базу данных MySQL
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

Console.WriteLine($"DEBUG_CONNECTION_STRING: {connectionString}");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));

// Настройка подключения к облачному хранилищу Supabase (S3)
var s3Config = builder.Configuration.GetSection("SupabaseS3");
var s3ClientConfig = new AmazonS3Config
{
    ServiceURL = s3Config["Endpoint"],
    ForcePathStyle = true // Это обязательно для Supabase, иначе он не поймет запросы
};
var s3Client = new AmazonS3Client(s3Config["AccessKey"], s3Config["SecretKey"], s3ClientConfig);
builder.Services.AddSingleton<IAmazonS3>(s3Client);


// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Включаем фонового робота-уборщика
builder.Services.AddHostedService<CleanupService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
