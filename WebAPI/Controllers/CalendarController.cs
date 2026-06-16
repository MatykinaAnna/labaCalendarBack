using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using WebAPI.DbContexts;
using WebAPI.Models.Events;
using WebAPI.Models.DTO;

namespace WebAPI.Controllers
{
    [ApiController]
    [Route("[controller]")]
    [Authorize]
    public class CalendarController : ControllerBase
    {
        private readonly ApplicationContext _context;

        public CalendarController(ApplicationContext context)
        {
            _context = context;
        }

        // 1. Получить все события конкретного пользователя
        [HttpGet("my-events")]
        public async Task<IActionResult> GetMyEvents()
        {
            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;
            if (string.IsNullOrEmpty(userLogin)) return Unauthorized("Не удалось определить пользователя.");

            var user = await _context.Users.FirstOrDefaultAsync(u => u.Login == userLogin);
            if (user == null) return NotFound("Пользователь не найден.");

            // Загружаем события, где текущий пользователь есть в списке участников
            var userEvents = await _context.Events
                .Where(e => _context.Set<EventParticipant>().Any(ep => ep.EventId == e.Id && ep.UserId == user.Id))
                .ToListAsync();

            var responseEvents = userEvents.AsEnumerable().Select(e => new
            {
                id = e.Id,
                title = e.Title,
                description = e.Description,
                startDate = DateTime.SpecifyKind(e.StartDate, DateTimeKind.Utc).ToString("o"),
                endDate = DateTime.SpecifyKind(e.EndDate, DateTimeKind.Utc).ToString("o"),
                isRecurring = e.IsRecurring,
                rRule = e.RRule,
                creatorId = e.UserId,
                isOwner = e.UserId == user.Id // Фронтенд скроет кнопку "Удалить" / "Редактировать" для чужих событий
            }).ToList();

            return Ok(responseEvents);
        }


        // Одиночное или совместное с другими пользователями
        [HttpPost("create")]
        public async Task<IActionResult> CreateEvent([FromBody] EventDto model)
        {
            if (model == null || string.IsNullOrEmpty(model.Title)) return BadRequest("Некорректные данные.");

            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Login == userLogin);
            if (user == null) return NotFound("Пользователь не найден.");

            var newEvent = new Event
            {
                Title = model.Title,
                Description = model.Description,
                StartDate = DateTime.SpecifyKind(model.StartDate, DateTimeKind.Utc),
                EndDate = DateTime.SpecifyKind(model.EndDate, DateTimeKind.Utc),
                UserId = user.Id, // Создатель
                IsRecurring = model.IsRecurring,
                RRule = model.RRule
            };

            _context.Events.Add(newEvent);
            await _context.SaveChangesAsync(); // Сохраняем, чтобы сгенерировался newEvent.Id

            // Автоматически добавляем создателя в участники
            var participants = new List<EventParticipant>
            {
                new EventParticipant { EventId = newEvent.Id, UserId = user.Id }
            };

            // Добавляем приглашенных коллег (если они переданы во фронтенде)
            if (model.ParticipantIds != null && model.ParticipantIds.Count > 0)
            {
                var uniqueIds = model.ParticipantIds.Where(id => id != user.Id).Distinct();
                foreach (var pId in uniqueIds)
                {
                    participants.Add(new EventParticipant { EventId = newEvent.Id, UserId = pId });
                }
            }

            _context.Set<EventParticipant>().AddRange(participants);
            await _context.SaveChangesAsync();

            var response = new
            {
                id = newEvent.Id,
                title = newEvent.Title,
                description = newEvent.Description,
                startDate = newEvent.StartDate.ToString("o"),
                endDate = newEvent.EndDate.ToString("o"),
                isRecurring = newEvent.IsRecurring,
                rRule = newEvent.RRule,
                creatorId = newEvent.UserId,
                isOwner = true
            };

            return Ok(response);
        }


        // 3. Обновить существующее событие
        [HttpPut("update")]
        public async Task<IActionResult> UpdateEvent([FromBody] UpdateEventDto model)
        {
            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Login == userLogin);
            if (user == null) return Unauthorized();

            var existingEvent = await _context.Events.FirstOrDefaultAsync(e => e.Id == model.Id);
            if (existingEvent == null) return NotFound("Событие не найдено.");

            // Проверка прав: редактировать структуру может только создатель
            if (existingEvent.UserId != user.Id)
            {
                return Forbid("Вы не можете изменять чужое событие.");
            }

            existingEvent.Title = model.Title;
            existingEvent.Description = model.Description;
            existingEvent.StartDate = DateTime.SpecifyKind(model.StartDate, DateTimeKind.Utc);
            existingEvent.EndDate = DateTime.SpecifyKind(model.EndDate, DateTimeKind.Utc);
            existingEvent.IsRecurring = model.IsRecurring;
            existingEvent.RRule = model.RRule;

            // Опционально: Обновление состава участников (если фронтенд передает новый список)
            if (model.ParticipantIds != null)
            {
                // Удаляем старых участников
                var oldParticipants = _context.Set<EventParticipant>().Where(ep => ep.EventId == existingEvent.Id);
                _context.Set<EventParticipant>().RemoveRange(oldParticipants);

                // Формируем новый список (включая создателя)
                var newParticipants = model.ParticipantIds.Where(id => id != user.Id).Distinct()
                    .Select(pId => new EventParticipant { EventId = existingEvent.Id, UserId = pId })
                    .ToList();
                newParticipants.Add(new EventParticipant { EventId = existingEvent.Id, UserId = user.Id });

                _context.Set<EventParticipant>().AddRange(newParticipants);
            }

            await _context.SaveChangesAsync();

            var response = new
            {
                id = existingEvent.Id,
                title = existingEvent.Title,
                description = existingEvent.Description,
                startDate = existingEvent.StartDate.ToString("o"),
                endDate = existingEvent.EndDate.ToString("o"),
                isRecurring = existingEvent.IsRecurring,
                rRule = existingEvent.RRule,
                creatorId = existingEvent.UserId,
                isOwner = true
            };

            return Ok(response);
        }

        // 4. Удалить событие
        [HttpDelete("delete/{id}")]
        public async Task<IActionResult> DeleteEvent(int id)
        {
            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Login == userLogin);
            if (user == null) return Unauthorized();

            // Ищем событие строго по Id
            var existingEvent = await _context.Events.FirstOrDefaultAsync(e => e.Id == id);
            if (existingEvent == null) return NotFound("Событие не найдено.");

            // Проверяем, является ли пользователь создателем
            if (existingEvent.UserId != user.Id)
            {
                return Forbid("Вы не можете удалить это событие, так как не являетесь его создателем.");
            }

            // При удалении события благодаря Cascade Delete удалятся и записи из EventParticipants
            _context.Events.Remove(existingEvent);
            await _context.SaveChangesAsync();

            return Ok(new { message = "Совместное событие успешно удалено для всех участников." });
        }

        // Получить список всех пользователей системы для приглашения
        [HttpGet("available-users")]
        public async Task<IActionResult> GetAvailableUsers()
        {
            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;

            // Получаем всех пользователей, кроме текущего (самого себя приглашать не нужно)
            var users = await _context.Users
                .Where(u => u.Login != userLogin)
                .Select(u => new
                {
                    id = u.Id,
                    login = u.Login
                    // Если в вашей модели User есть имя (например, u.Name), добавьте его сюда
                })
                .ToListAsync();

            return Ok(users);
        }

        // Позволяет приглашенному участнику выйти из совместного события
        [HttpPost("leave/{id}")]
        public async Task<IActionResult> LeaveEvent(int id)
        {
            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Login == userLogin);
            if (user == null) return Unauthorized();

            // Ищем запись об участии текущего пользователя в этом событии
            var participantRecord = await _context.EventParticipants
                .FirstOrDefaultAsync(ep => ep.EventId == id && ep.UserId == user.Id);

            if (participantRecord == null)
            {
                return NotFound("Вы не являетесь участником этого события или оно не существует.");
            }

            // Проверяем, не является ли пользователь создателем встречи
            var currentEvent = await _context.Events.FindAsync(id);
            if (currentEvent != null && currentEvent.UserId == user.Id)
            {
                return BadRequest("Организатор встречи не может просто выйти из нее. Вы должны удалить событие целиком.");
            }

            // Удаляем только запись о связи пользователя со встречей
            _context.EventParticipants.Remove(participantRecord);
            await _context.SaveChangesAsync();

            return Ok(new { message = "Вы успешно покинули совместное событие." });
        }


    }

    // --- Обновленные DTO классы ---

    public class EventDto
    {
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public bool IsRecurring { get; set; }
        public string? RRule { get; set; }
        public List<int> ParticipantIds { get; set; } = new List<int>();
    }

    public class UpdateEventDto
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public bool IsRecurring { get; set; }
        public string? RRule { get; set; }
        public List<int>? ParticipantIds { get; set; } 
    }

}
