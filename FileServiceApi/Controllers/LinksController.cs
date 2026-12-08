using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Threading.Tasks;

namespace FileServiceApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class LinksController : ControllerBase
    {
        private readonly AppDbContext _context;

        public LinksController(AppDbContext context)
        {
            _context = context;
        }

        // POST: api/links/generate
        [HttpPost("generate")]
        public async Task<IActionResult> GenerateLink([FromBody] LinkRequest request)
        {
            var file = await _context.Files.FindAsync(request.FileId);
            if (file == null)
                return NotFound("Файл не найден.");

            var token = Guid.NewGuid().ToString("N").Substring(0, 16);

            var link = new Link
            {
                FileId = request.FileId,
                Token = token,
                CreatedAt = DateTime.Now,
                ExpiresAt = request.ExpiresAt
            };


            _context.Links.Add(link);

            try
            {
                // Пытаемся сохранить. В этот момент сработает наш триггер.
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) // Ловим ошибку от базы данных
            {
                // Если внутри ошибки есть текст от нашего триггера, возвращаем его
                if (ex.InnerException != null && ex.InnerException.Message.Contains("Нельзя создать ссылку"))
                {
                    return BadRequest("Нельзя создать ссылку на просроченный файл.");
                }
                return BadRequest("Ошибка базы данных при создании ссылки.");
            }

            var downloadUrl = $"{Request.Scheme}://{Request.Host}/api/files/download/{token}";
            return Ok(new { Link = downloadUrl, ExpiresAt = link.ExpiresAt });
        }
    }

    // Класс для приема данных от клиента
    public class LinkRequest
    {
        public int FileId { get; set; }
        public DateTime? ExpiresAt { get; set; }
    }
}