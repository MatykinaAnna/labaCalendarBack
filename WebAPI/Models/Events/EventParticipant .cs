using System.ComponentModel.DataAnnotations.Schema;
using WebAPI.Models.Users;  // <-- ДОБАВЛЯЕМ СЮДА
using WebAPI.Models.Events; // Добавьте, если класс Event находится в другой папке

namespace WebAPI.Models.Events
{
    [Table("EventParticipants")]
    public class EventParticipant
    {
        public int EventId { get; set; }
        [ForeignKey("EventId")]
        public Event? Event { get; set; }

        public int UserId { get; set; }
        [ForeignKey("UserId")]
        public User? User { get; set; }
    }
}
