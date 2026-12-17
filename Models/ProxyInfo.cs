using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Parser.Models
{
    public class ProxyInfo
    {
        public string Address { get; set; } // host:port
        public string Username { get; set; }
        public string Password { get; set; }
    }
}
