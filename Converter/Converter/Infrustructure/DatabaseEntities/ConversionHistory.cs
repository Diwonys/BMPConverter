using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Converter.Infrustructure.DatabaseEntities
{
    public class ConversionHistory
    {
        public int Id { get; set; }

        public string SourcePath { get; set; } = string.Empty;
        public string OutputPath { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public bool IsDeleted { get; set; }
        public DateTime ConvertedAt { get; set; }
    }
}
