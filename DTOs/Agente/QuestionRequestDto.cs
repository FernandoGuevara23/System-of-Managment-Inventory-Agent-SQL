using System.ComponentModel.DataAnnotations;

namespace TRG2._0_VNET.DTOs.Agente
{
    public class QuestionRequestDto
    {
        [Required]
        [StringLength(1000, MinimumLength = 3)]
        public string Question { get; set; }
        = string.Empty;

        public Guid? ConversationId { get; set; }
    }
}
