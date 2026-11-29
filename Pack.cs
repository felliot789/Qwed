using System;

namespace Qwed
{
    static class Pack
    {
        public static void Main(string[] args)
        {
            if (args.Length != 3) throw new ArgumentException("Pass the core EXE, destination EXE, and asset folder.");
            PortableBundle.Pack(args[0], args[1], args[2]);
            Console.WriteLine("Single-file Qwed built: " + args[1]);
        }
    }
}
