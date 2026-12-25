using System.IO;

namespace Scrinium.Search.Scan
{
    /// <summary>The binary arithmetic encoder that JBIG2 (T.88, annex E) and JPEG 2000 (T.800, annex C) share: each bit is written with the odds learnt in its context.</summary>
    sealed class MqEncoder
    {
        static readonly ushort[] Odds =
        {
            0x5601,0x3401,0x1801,0x0AC1,0x0521,0x0221,0x5601,0x5401,0x4801,0x3801,0x3001,0x2401,0x1C01,0x1601,0x5601,0x5401,
            0x5101,0x4801,0x3801,0x3401,0x3001,0x2801,0x2401,0x2201,0x1C01,0x1801,0x1601,0x1401,0x1201,0x1101,0x0AC1,0x09C1,
            0x08A1,0x0521,0x0441,0x02A1,0x0221,0x0141,0x0111,0x0085,0x0049,0x0025,0x0015,0x0009,0x0005,0x0001,0x5601,
        };
        static readonly byte[] AfterLikely =
        {
            1,2,3,4,5,38,7,8,9,10,11,12,13,29,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,45,46,
        };
        static readonly byte[] AfterUnlikely =
        {
            1,6,9,12,29,33,6,14,14,14,17,18,20,21,14,14,15,16,17,18,19,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,46,
        };

        readonly MemoryStream _out = new MemoryStream();
        readonly byte[] _contexts; // state << 1 | likely bit
        uint _code, _interval = 0x8000;
        int _room = 12, _byte = -1; // -1: nothing yet

        public MqEncoder(int contexts) { _contexts = new byte[contexts]; }

        public void Start(int context, int state) { _contexts[context] = (byte)(state << 1); }

        /// <summary>Whole bytes that no longer change, except for a carry into the last one.</summary>
        public int Length { get { return (int)_out.Length + (_byte >= 0 ? 1 : 0); } }

        public void Encode(int context, int bit)
        {
            int state = _contexts[context] >> 1, likely = _contexts[context] & 1;
            uint odds = Odds[state];
            _interval -= odds;
            if (bit == likely)
            {
                if ((_interval & 0x8000) != 0) { _code += odds; return; }
                if (_interval < odds) _interval = odds; else _code += odds;
                _contexts[context] = (byte)(AfterLikely[state] << 1 | likely);
            }
            else
            {
                if (_interval < odds) _code += odds; else _interval = odds;
                if (state == 0 || state == 6 || state == 14) likely ^= 1;
                _contexts[context] = (byte)(AfterUnlikely[state] << 1 | likely);
            }
            do
            {
                _interval <<= 1; _code <<= 1;
                if (--_room == 0) NextByte();
            }
            while ((_interval & 0x8000) == 0);
        }

        void NextByte()
        {
            if (_byte != 0xFF && _code >= 0x8000000) { _byte++; if (_byte == 0xFF) _code &= 0x7FFFFFF; } // the carry
            if (_byte >= 0) _out.WriteByte((byte)_byte);
            if (_byte == 0xFF) { _byte = (int)(_code >> 20); _code &= 0xFFFFF; _room = 7; } // a bit of room after 0xFF, so that nothing looks like a marker
            else { _byte = (int)(_code >> 19) & 0xFF; _code &= 0x7FFFF; _room = 8; }
        }

        /// <summary>Closes the data. A last 0xFF is left out: the reader supplies it.</summary>
        public byte[] Finish()
        {
            var top = _code + _interval;
            _code |= 0xFFFF;
            if (_code >= top) _code -= 0x8000;
            _code <<= _room; NextByte();
            _code <<= _room; NextByte();
            if (_byte != 0xFF) _out.WriteByte((byte)_byte);
            return _out.ToArray();
        }
    }
}
