using Amazon.S3;
using Microsoft.EntityFrameworkCore;

namespace FileServiceApi
{
    public class CleanupService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IAmazonS3 _s3Client;
        private readonly IConfiguration _config;

        public CleanupService(IServiceProvider serviceProvider, IAmazonS3 s3Client, IConfiguration config)
        {
            _serviceProvider = serviceProvider;
            _s3Client = s3Client;
            _config = config;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Робот просыпается каждую минуту
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using (var scope = _serviceProvider.CreateScope())
                    {
                        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                        // Ищем файлы, у которых время жизни уже истекло
                        var expiredFiles = await context.Files
                            .Where(f => f.ExpiresAt.HasValue && f.ExpiresAt.Value < DateTime.Now)
                            .ToListAsync(stoppingToken);

                        var bucketName = _config["SupabaseS3:BucketName"]!;
                        int deletedCount = 0;

                        foreach (var file in expiredFiles)
                        {
                            try
                            {
                                // 1. Удаляем из облака Supabase
                                var fileNameInS3 = file.StoragePath.Split('/').Last();
                                try
                                {
                                    await _s3Client.DeleteObjectAsync(bucketName, fileNameInS3, stoppingToken);
                                }
                                catch { /* Если файла уже нет в S3, просто идем дальше */ }

                                // 2. Удаляем связи напрямую в БД (ExecuteDeleteAsync не загружает объекты в память)
                                await context.Links.Where(l => l.FileId == file.Id).ExecuteDeleteAsync(stoppingToken);
                                await context.Accesses.Where(a => a.FileId == file.Id).ExecuteDeleteAsync(stoppingToken);

                                // 3. Удаляем запись о файле из базы
                                context.Files.Remove(file);
                                await context.SaveChangesAsync(stoppingToken);

                                deletedCount++;
                            }
                            catch (Exception ex)
                            {
                                // Если один файл не удалился, пишем ошибку и идем к следующему
                                Console.WriteLine($"Ошибка при удалении файла ID {file.Id}: {ex.InnerException?.Message ?? ex.Message}");
                                context.Entry(file).State = EntityState.Detached; // Отвязываем от контекста
                            }
                        }

                        if (deletedCount > 0)
                        {
                            Console.WriteLine($"Робот-уборщик удалил {deletedCount} просроченных файлов.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Критическая ошибка в роботе-уборщике: {ex.Message}");
                }

                // Спим 1 минуту перед следующей проверкой
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }
    }
}