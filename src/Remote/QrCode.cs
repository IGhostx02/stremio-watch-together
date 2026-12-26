namespace StremioWT
{
    // Petit encodeur de QR code (ISO 18004) : texte en octets, correction d'erreur M, versions 1 à 10 (213 octets),
    // largement assez pour le lien de la télécommande. Évite une dépendance pour garder l'exe à 1 Mo.
    static class QrCode
    {
        // Par version : octets de correction par bloc, blocs courts, octets de données par bloc court, blocs longs (un octet de plus).
        static readonly int[][] Blocks =
        {
            null, new[] { 10, 1, 16, 0 }, new[] { 16, 1, 28, 0 }, new[] { 26, 1, 44, 0 }, new[] { 18, 2, 32, 0 }, new[] { 24, 2, 43, 0 },
            new[] { 16, 4, 27, 0 }, new[] { 18, 4, 31, 0 }, new[] { 22, 2, 38, 2 }, new[] { 22, 3, 36, 2 }, new[] { 26, 4, 43, 1 },
        };
        static readonly int[][] Alignment =
        {
            null, new int[0], new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 },
            new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 },
        };

        // Modules noirs, [ligne, colonne], sans la marge blanche (à dessiner autour : 4 modules conseillés).
        public static bool[,] Encode(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            for (int version = 1; version < Blocks.Length; version++)
            {
                int capacity = DataBytes(version), lengthBits = version < 10 ? 8 : 16;
                if (4 + lengthBits + bytes.Length * 8 <= capacity * 8) return Draw(version, Interleave(version, Data(bytes, lengthBits, capacity)));
            }
            throw new ArgumentException("texte trop long pour un QR code : " + bytes.Length + " octets");
        }

        static int DataBytes(int version) { var b = Blocks[version]; return b[1] * b[2] + b[3] * (b[2] + 1); }

        static byte[] Data(byte[] bytes, int lengthBits, int capacity)
        {
            var bits = new List<bool>();
            void Add(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) != 0); }
            Add(4, 4); // mode « octets »
            Add(bytes.Length, lengthBits);
            foreach (var b in bytes) Add(b, 8);
            Add(0, Math.Min(4, capacity * 8 - bits.Count));
            Add(0, (8 - bits.Count % 8) % 8);
            for (int pad = 0xEC; bits.Count < capacity * 8; pad ^= 0xEC ^ 0x11) Add(pad, 8);
            var data = new byte[capacity];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) data[i / 8] |= (byte)(128 >> i % 8);
            return data;
        }

        static byte[] Interleave(int version, byte[] data)
        {
            int ecc = Blocks[version][0], shorts = Blocks[version][1], size = Blocks[version][2], count = shorts + Blocks[version][3];
            var parts = new List<byte[]>();
            for (int i = 0, at = 0; i < count; i++)
            {
                var part = data.Skip(at).Take(size + (i < shorts ? 0 : 1)).ToArray();
                at += part.Length;
                parts.Add(part);
            }
            var result = new List<byte>();
            for (int i = 0; i <= size; i++) foreach (var p in parts) if (i < p.Length) result.Add(p[i]);
            var checks = parts.Select(p => ReedSolomon(p, ecc)).ToList();
            for (int i = 0; i < ecc; i++) foreach (var c in checks) result.Add(c[i]);
            return result.ToArray();
        }

        static int Multiply(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--) z = z << 1 ^ (z >> 7) * 0x11D ^ (y >> i & 1) * x;
            return z;
        }

        static byte[] ReedSolomon(byte[] data, int degree)
        {
            var divisor = new int[degree];
            divisor[degree - 1] = 1;
            for (int i = 0, root = 1; i < degree; i++, root = Multiply(root, 2))
                for (int j = 0; j < degree; j++) divisor[j] = Multiply(divisor[j], root) ^ (j + 1 < degree ? divisor[j + 1] : 0);
            var rest = new byte[degree];
            foreach (var b in data)
            {
                int factor = b ^ rest[0];
                for (int j = 0; j < degree; j++) rest[j] = (byte)((j + 1 < degree ? rest[j + 1] : 0) ^ Multiply(divisor[j], factor));
            }
            return rest;
        }

        static bool[,] Draw(int version, byte[] codewords)
        {
            int size = 17 + 4 * version;
            var dark = new bool[size, size];
            var reserved = new bool[size, size];
            void Set(int row, int col, bool on) { dark[row, col] = on; reserved[row, col] = true; }

            for (int i = 0; i < size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
            foreach (var (r, c) in new[] { (3, 3), (3, size - 4), (size - 4, 3) })
                for (int dr = -4; dr <= 4; dr++)
                    for (int dc = -4; dc <= 4; dc++)
                    {
                        int ring = Math.Max(Math.Abs(dr), Math.Abs(dc));
                        if (r + dr >= 0 && r + dr < size && c + dc >= 0 && c + dc < size) Set(r + dr, c + dc, ring != 2 && ring != 4);
                    }
            var align = Alignment[version];
            foreach (var r in align)
                foreach (var c in align)
                {
                    if ((r == 6 && c == 6) || (r == 6 && c == size - 7) || (r == size - 7 && c == 6)) continue;
                    for (int dr = -2; dr <= 2; dr++)
                        for (int dc = -2; dc <= 2; dc++) Set(r + dr, c + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);
                }
            if (version >= 7)
            {
                int rest = version;
                for (int i = 0; i < 12; i++) rest = rest << 1 ^ (rest >> 11) * 0x1F25;
                int info = version << 12 | rest;
                for (int i = 0; i < 18; i++)
                {
                    bool on = (info >> i & 1) != 0;
                    Set(i / 3, size - 11 + i % 3, on);
                    Set(size - 11 + i % 3, i / 3, on);
                }
            }
            void Format(int mask)
            {
                int rest = mask; // niveau M : deux bits à zéro devant le masque
                for (int i = 0; i < 10; i++) rest = rest << 1 ^ (rest >> 9) * 0x537;
                int info = (mask << 10 | rest) ^ 0x5412;
                for (int i = 0; i < 15; i++)
                {
                    bool on = (info >> i & 1) != 0;
                    Set(i < 6 ? i : i < 8 ? i + 1 : size - 15 + i, 8, on);
                    Set(8, i < 8 ? size - 1 - i : i < 9 ? 7 : 14 - i, on);
                }
                Set(size - 8, 8, true);
            }
            Format(0);

            int bit = 0;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int step = 0; step < size; step++)
                    for (int col = right; col > right - 2; col--)
                    {
                        int row = (right + 1 & 2) == 0 ? size - 1 - step : step;
                        if (reserved[row, col]) continue;
                        if (bit < codewords.Length * 8) dark[row, col] = (codewords[bit / 8] >> 7 - bit % 8 & 1) != 0;
                        bit++;
                    }
            }

            void Mask(int mask)
            {
                for (int r = 0; r < size; r++)
                    for (int c = 0; c < size; c++)
                        if (!reserved[r, c]) dark[r, c] ^= Masked(mask, r, c);
            }
            int best = 0, lowest = int.MaxValue;
            for (int mask = 0; mask < 8; mask++)
            {
                Format(mask); Mask(mask);
                int penalty = Penalty(dark, size);
                if (penalty < lowest) { lowest = penalty; best = mask; }
                Mask(mask);
            }
            Format(best); Mask(best);
            return dark;
        }

        static bool Masked(int mask, int r, int c)
        {
            switch (mask)
            {
                case 0: return (r + c) % 2 == 0;
                case 1: return r % 2 == 0;
                case 2: return c % 3 == 0;
                case 3: return (r + c) % 3 == 0;
                case 4: return (r / 2 + c / 3) % 2 == 0;
                case 5: return r * c % 2 + r * c % 3 == 0;
                case 6: return (r * c % 2 + r * c % 3) % 2 == 0;
                default: return ((r + c) % 2 + r * c % 3) % 2 == 0;
            }
        }

        // Motifs gênants pour les lecteurs (longues lignes, carrés 2x2, faux repères, déséquilibre) : on garde le masque qui en a le moins.
        static int Penalty(bool[,] dark, int size)
        {
            int penalty = 0, total = 0;
            for (int i = 0; i < size; i++)
                foreach (bool byRow in new[] { true, false })
                {
                    int run = 0, history = 0;
                    for (int j = 0; j < size; j++)
                    {
                        bool on = byRow ? dark[i, j] : dark[j, i];
                        run = j > 0 && on == ((history & 1) != 0) ? run + 1 : 1;
                        if (run == 5) penalty += 3; else if (run > 5) penalty++;
                        history = (history << 1 | (on ? 1 : 0)) & 0x7FF;
                        if (j >= 10 && (history == 0x05D || history == 0x5D0)) penalty += 40;
                        if (byRow && on) total++;
                    }
                }
            for (int r = 1; r < size; r++)
                for (int c = 1; c < size; c++)
                    if (dark[r, c] == dark[r - 1, c] && dark[r, c] == dark[r, c - 1] && dark[r, c] == dark[r - 1, c - 1]) penalty += 3;
            return penalty + Math.Abs(total * 20 - size * size * 10) / (size * size) * 10;
        }
    }
}
