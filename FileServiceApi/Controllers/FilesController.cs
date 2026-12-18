using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Threading.Tasks;
using Amazon.S3;
using Amazon.S3.Model;

namespace FileServiceApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class FilesController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IAmazonS3 _s3Client;
        private readonly IConfiguration _config;
        public FilesController(AppDbContext context, IAmazonS3 s3Client, IConfiguration config)
        {
            _context = context;
            _s3Client = s3Client;
            _config = config;
        }

        [HttpPost("upload")]
        public async Task<IActionResult> UploadFile([FromForm] FileUploadRequest request)
        {
            if (request.File == null || request.File.Length == 0)
                return BadRequest("Файл не выбран.");
            if (request.File.Length > 50 * 1024 * 1024)
                return BadRequest("Файл слишком большой. Максимум 50 МБ.");

            var uniqueFileName = Guid.NewGuid().ToString() + Path.GetExtension(request.File.FileName);
            var bucketName = _config["SupabaseS3:BucketName"]!;

            using (var stream = request.File.OpenReadStream())
            {
                using var memoryStream = new MemoryStream();
                await request.File.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                var putRequest = new PutObjectRequest
                {
                    BucketName = bucketName,
                    Key = uniqueFileName,
                    InputStream = memoryStream,
                    ContentType = request.File.ContentType,
                    UseChunkEncoding = false
                };

                putRequest.Headers.ContentLength = request.File.Length;

                await _s3Client.PutObjectAsync(putRequest);
            }

            var endpoint = _config["SupabaseS3:Endpoint"]!;
            var projectId = endpoint.Replace("https://", "").Split('.')[0];
            var publicUrl = $"https://{projectId}.supabase.co/storage/v1/object/public/{bucketName}/{uniqueFileName}";

            var fileEntity = new FileEntity
            {
                UserId = request.UserId,
                Filename = request.File.FileName,
                FileType = request.File.ContentType,
                SizeBytes = request.File.Length,
                StoragePath = publicUrl,
                UploadedAt = DateTime.UtcNow,
                ExpiresAt = request.ExpiresAt
            };

            _context.Files.Add(fileEntity);
            await _context.SaveChangesAsync();

            return Ok(fileEntity);
        }
        [HttpGet("download/{token}")]
        public async Task<IActionResult> DownloadFile(string token)
        {
            var link = await _context.Links.FirstOrDefaultAsync(l => l.Token == token);
            if (link == null)
                return NotFound("Ссылка не найдена или недействительна.");

            if (link.ExpiresAt.HasValue && link.ExpiresAt.Value < DateTime.UtcNow)
                return BadRequest("Срок действия ссылки истек.");

            var file = await _context.Files.FindAsync(link.FileId);
            if (file == null)
                return NotFound("Файл был удален из системы.");

            if (file.ExpiresAt.HasValue && file.ExpiresAt.Value < DateTime.UtcNow)
                return BadRequest("Срок хранения файла истек. Файл больше недоступен.");

            var bucketName = _config["SupabaseS3:BucketName"]!;
            var fileNameInS3 = file.StoragePath.Split('/').Last();

            try
            {
                var getRequest = new GetObjectRequest
                {
                    BucketName = bucketName,
                    Key = fileNameInS3
                };

                var response = await _s3Client.GetObjectAsync(getRequest);

                return File(response.ResponseStream, file.FileType, file.Filename);
            }
            catch (AmazonS3Exception)
            {
                return NotFound("Файл не найден в облачном хранилище.");
            }
        }
        [HttpDelete("{id}/user/{userId}")]
        public async Task<IActionResult> DeleteFile(int id, int userId)
        {
            var file = await _context.Files.FindAsync(id);
            if (file == null) return NotFound("Файл не найден.");

            bool isOwner = file.UserId == userId;
            bool isEditor = false;

            if (!isOwner)
            {
                var access = await _context.Accesses.FirstOrDefaultAsync(a => a.FileId == id && a.UserId == userId);
                isEditor = access != null && access.CanEdit;
            }

            if (!isOwner && !isEditor)
                return StatusCode(403, "У вас нет прав на удаление этого файла.");

            var bucketName = _config["SupabaseS3:BucketName"]!;
            var fileNameInS3 = file.StoragePath.Split('/').Last();

            try
            {
                var deleteRequest = new DeleteObjectRequest
                {
                    BucketName = bucketName,
                    Key = fileNameInS3
                };
                await _s3Client.DeleteObjectAsync(deleteRequest);
            }
            catch { }

            var links = _context.Links.Where(l => l.FileId == id);
            _context.Links.RemoveRange(links);
            var accesses = _context.Accesses.Where(a => a.FileId == id);
            _context.Accesses.RemoveRange(accesses);

            _context.Files.Remove(file);
            await _context.SaveChangesAsync();

            return Ok($"Файл '{file.Filename}' успешно удален.");
        }

        [HttpGet("user/{userId}")]
        public async Task<IActionResult> GetUserFiles(int userId)
        {
            var result = await _context.Files
                .Where(f => f.UserId == userId || _context.Accesses.Any(a => a.FileId == f.Id && a.UserId == userId))
                .OrderByDescending(f => f.UploadedAt)
                .Select(f => new FileDto
                {
                    Id = f.Id,
                    Filename = f.Filename,
                    FileType = f.FileType,
                    SizeBytes = f.SizeBytes,
                    ExpiresAt = f.ExpiresAt,
                    IsOwner = f.UserId == userId,
                    CanEdit = f.UserId == userId || _context.Accesses.Any(a => a.FileId == f.Id && a.UserId == userId && a.CanEdit)
                })
                .ToListAsync();

            return Ok(result);
        }

        [HttpGet("download-by-id/{id}")]
        public async Task<IActionResult> DownloadFileById(int id)
        {
            var file = await _context.Files.FindAsync(id);
            if (file == null) return NotFound("Файл не найден в базе.");

            if (file.ExpiresAt.HasValue && file.ExpiresAt.Value < DateTime.UtcNow)
                return BadRequest("Срок хранения файла истек.");

            var bucketName = _config["SupabaseS3:BucketName"]!;
            var fileNameInS3 = file.StoragePath.Split('/').Last();

            try
            {
                var getRequest = new GetObjectRequest
                {
                    BucketName = bucketName,
                    Key = fileNameInS3
                };

                var response = await _s3Client.GetObjectAsync(getRequest);

                return File(response.ResponseStream, file.FileType, file.Filename);
            }
            catch (AmazonS3Exception)
            {
                return NotFound("Файл не найден в облачном хранилище.");
            }
        }

        [HttpPost("share")]
        public async Task<IActionResult> ShareFile([FromBody] ShareRequest request)
        {

            var file = await _context.Files.FindAsync(request.FileId);
            if (file == null) return NotFound("Файл не найден.");

            var targetUser = await _context.Users.FirstOrDefaultAsync(u => u.Email == request.TargetEmail);
            if (targetUser == null) return NotFound("Пользователь с таким email не найден в системе.");

            var existingAccess = await _context.Accesses
                .FirstOrDefaultAsync(a => a.FileId == request.FileId && a.UserId == targetUser.Id);

            if (existingAccess != null) return BadRequest("Доступ этому пользователю уже предоставлен.");

            var access = new Access
            {
                FileId = request.FileId,
                UserId = targetUser.Id,
                CanEdit = request.CanEdit
            };

            _context.Accesses.Add(access);
            await _context.SaveChangesAsync();

            return Ok($"Доступ к файлу '{file.Filename}' предоставлен пользователю {targetUser.Email}.");
        }

        [HttpGet("{fileId}/access")]
        public async Task<IActionResult> GetFileAccess(int fileId)
        {
            var accesses = await _context.Accesses
                .Where(a => a.FileId == fileId)
                .Join(_context.Users,
                      a => a.UserId,
                      u => u.Id,
                      (a, u) => new { UserId = u.Id, Email = u.Email })
                .ToListAsync();

            return Ok(accesses);
        }

        [HttpDelete("{fileId}/access/{userId}")]
        public async Task<IActionResult> RevokeAccess(int fileId, int userId)
        {
            var access = await _context.Accesses
                .FirstOrDefaultAsync(a => a.FileId == fileId && a.UserId == userId);

            if (access == null)
                return NotFound("Доступ не найден.");

            _context.Accesses.Remove(access);
            await _context.SaveChangesAsync();

            return Ok("Доступ успешно отозван.");
        }





    }
    public class ShareRequest
    {
        public int FileId { get; set; }
        public string TargetEmail { get; set; } = string.Empty;
        public bool CanEdit { get; set; } = false;
    }
}