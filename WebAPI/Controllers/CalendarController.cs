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

        // 1. Получить события (для обычного юзера — его личные, для admin — вообще все)
        [HttpGet("my-events")]
        public async Task<IActionResult> GetMyEvents()
        {
            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;
            if (string.IsNullOrEmpty(userLogin)) return Unauthorized("Не удалось определить пользователя.");

            var user = await _context.Users.FirstOrDefaultAsync(u => u.Login == userLogin);
            if (user == null) return NotFound("Пользователь не найден.");

            // Проверяем, является ли пользователь администратором
            bool isAdmin = user.Role == "admin";

            List<Event> eventsToLoad;

            if (isAdmin)
            {
                // Администратор: загружаем абсолютно все события из базы данных
                eventsToLoad = await _context.Events.ToListAsync();
            }
            else
            {
                // Обычный пользователь: ищем ID только тех событий, где он есть в участниках
                var userEventIds = await _context.Set<EventParticipant>()
                    .Where(ep => ep.UserId == user.Id)
                    .Select(ep => ep.EventId)
                    .ToListAsync();

                eventsToLoad = await _context.Events
                    .Where(e => userEventIds.Contains(e.Id))
                    .ToListAsync();
            }

            // Собираем ID всех выбранных событий, чтобы одним запросом достать их участников
            var selectedEventIds = eventsToLoad.Select(e => e.Id).ToList();

            // Загружаем всех участников для выбранных событий (id и login)
            var allParticipants = await _context.Set<EventParticipant>()
                .Where(ep => selectedEventIds.Contains(ep.EventId))
                .Select(ep => new
                {
                    ep.EventId,
                    ep.UserId,
                    ep.User.Login
                })
                .ToListAsync();

            // Формируем финальный ответ для фронтенда
            var responseEvents = eventsToLoad.Select(e => {
                // Фильтруем участников конкретно для этого события
                var eventParts = allParticipants
                    .Where(p => p.EventId == e.Id)
                    .Select(p => new { id = p.UserId, login = p.Login })
                    .ToList();

                return new
                {
                    id = e.Id,
                    title = e.Title,
                    description = e.Description,
                    startDate = DateTime.SpecifyKind(e.StartDate, DateTimeKind.Utc).ToString("o"),
                    endDate = DateTime.SpecifyKind(e.EndDate, DateTimeKind.Utc).ToString("o"),
                    isRecurring = e.IsRecurring,
                    rRule = e.RRule,
                    creatorId = e.UserId,

                    // ПРАВА: Пользователь владеет событием ЛИБО он является администратором
                    isOwner = e.UserId == user.Id || isAdmin,

                    // Событие совместное, если участников больше одного
                    isShared = eventParts.Count > 1,

                    // Возвращаем список участников (или null, если оно индивидуальное)
                    participants = eventParts.Count > 1 ? eventParts : null
                };
            }).ToList();

            return Ok(responseEvents);
        }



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

            // Создаем список участников и сразу связываем их через объект newEvent
            var participants = new List<EventParticipant>
            {
                new EventParticipant { Event = newEvent, UserId = user.Id }
            };

            // Добавляем приглашенных коллег
            if (model.ParticipantIds != null && model.ParticipantIds.Count > 0)
            {
                var uniqueIds = model.ParticipantIds.Where(id => id != user.Id).Distinct();
                foreach (var pId in uniqueIds)
                {
                    participants.Add(new EventParticipant { Event = newEvent, UserId = pId });
                }
            }

            // Добавляем все объекты в контекст. Сам newEvent добавится автоматически,
            // так как он привязан к каждому участнику.
            _context.Set<EventParticipant>().AddRange(participants);

            // Один единственный вызов: если что-то пойдет не так, база данных не изменится вообще
            await _context.SaveChangesAsync();

            var response = new
            {
                id = newEvent.Id, // Здесь ID уже гарантированно сгенерирован базой данных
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

        // 4. Удалить событие (Доступно автору или администратору)
        [HttpDelete("delete/{id}")]
        public async Task<IActionResult> DeleteEvent(int id)
        {
            var userLogin = User.FindFirst(ClaimTypes.Name)?.Value;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Login == userLogin);
            if (user == null) return Unauthorized();

            // Ищем событие строго по Id
            var existingEvent = await _context.Events.FirstOrDefaultAsync(e => e.Id == id);
            if (existingEvent == null) return NotFound("Событие не найдено.");

            // ПРОВЕРКА ПРАВ: Удалять может только создатель ЛИБО администратор
            bool isAdmin = user.Role == "admin";
            if (existingEvent.UserId != user.Id && !isAdmin)
            {
                return Forbid("Вы не можете удалить это событие, так как не являетесь его создателем или администратором.");
            }

            // При удалении события благодаря Cascade Delete удалятся и записи из EventParticipants
            _context.Events.Remove(existingEvent);
            await _context.SaveChangesAsync();

            return Ok(new { message = "Событие успешно удалено." });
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
