using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace AnafixtechInformaticaSite.Services
{
    public class TokenService
    {
        public static string GenerateToken(string userId, string name, bool isAdmin, string secretKey)
        {
            var role = isAdmin ? "Admin" : "User";

            var tokenHandler = new JwtSecurityTokenHandler();

            // Mesmo encoding usado na validação (Program.cs). Com ASCII, caracteres acentuados
            // da chave viravam '?' e a assinatura podia divergir entre emissão e conferência.
            var key = System.Text.Encoding.UTF8.GetBytes(secretKey);

            var tokenDescriptor = new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(new[]
                {
                    new Claim("id", userId),
                    new Claim(ClaimTypes.Name, name),
                    new Claim(ClaimTypes.Role, role)
                }),
                Expires = DateTime.UtcNow.AddHours(2),
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
            };
            var token = tokenHandler.CreateToken(tokenDescriptor);
            return tokenHandler.WriteToken(token);
        }

    }
}
