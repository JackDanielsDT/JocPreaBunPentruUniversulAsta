using System;
using System.Collections.Generic;
using System.Numerics;
using Silk.NET.Core;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace DoomDungeon
{
    // Raycasting engine inspired by DOOM/Wolfenstein 3D
    public class DoomDungeonGame : IDisposable
    {
        private IWindow _window = null!;
        private GL _gl = null!;
        private uint _vao, _vbo, _ebo;
        private uint _shaderProgram;
        
        // Dungeon map (1 = wall, 0 = empty)
        private readonly int[,] _map = new int[16, 16]
        {
            {1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1},
            {1,0,0,0,0,0,1,0,0,0,0,0,0,0,0,1},
            {1,0,0,0,0,0,1,0,0,0,0,0,0,0,0,1},
            {1,0,0,0,0,0,1,0,0,0,0,0,0,0,0,1},
            {1,0,0,1,1,0,1,0,0,1,0,0,0,0,0,1},
            {1,0,0,1,0,0,0,0,0,1,0,0,0,0,0,1},
            {1,0,0,1,0,0,0,0,0,1,1,1,1,0,0,1},
            {1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1},
            {1,0,1,1,0,0,0,0,0,0,0,0,0,0,0,1},
            {1,0,1,1,0,0,0,1,0,0,0,0,0,0,0,1},
            {1,0,0,0,0,0,0,1,0,0,0,0,0,0,0,1},
            {1,0,0,0,0,0,0,1,0,0,1,0,0,0,0,1},
            {1,0,0,1,1,1,1,1,0,0,1,0,0,0,0,1},
            {1,0,0,0,0,0,0,0,0,0,1,0,0,0,0,1},
            {1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1},
            {1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1}
        };

        // Player state
        private Vector2 _playerPos = new(8.0f, 8.0f);
        private float _playerAngle = 0.0f;
        private const float MoveSpeed = 3.0f;
        private const float RotSpeed = 2.0f;
        
        // Screen dimensions for raycasting
        private const int ScreenWidth = 640;
        private const int ScreenHeight = 480;
        private const float FOV = MathF.PI / 3.0f; // 60 degrees
        
        // Texture data for walls (simple procedural texture)
        private uint _texture;
        private readonly List<Vertex> _vertices = new();
        private readonly List<uint> _indices = new();
        
        private bool[] _keys = new bool[256];
        
        public void Run()
        {
            var options = WindowOptions.DefaultVulkan with
            {
                Size = new Vector2D<int>(ScreenWidth, ScreenHeight),
                Title = "DOOM-Style Dungeon Crawler",
                API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.Debug, new Version(3, 3))
            };
            
            _window = Window.Create(options);
            _window.Load += OnLoad;
            _window.Render += OnRender;
            _window.Update += OnUpdate;
            _window.Closing += OnClose;
            
            _window.Run();
        }
        
        private void OnLoad()
        {
            _gl = _window.CreateOpenGL();
            
            // Enable depth testing
            _gl.Enable(GLEnum.DepthTest);
            _gl.ClearColor(0.1f, 0.1f, 0.1f, 1.0f);
            
            // Create shader program
            CreateShaders();
            
            // Generate wall texture
            GenerateTexture();
            
            Console.WriteLine("Controls:");
            Console.WriteLine("  W/S - Move forward/backward");
            Console.WriteLine("  A/D - Rotate left/right");
            Console.WriteLine("  Arrow Keys - Alternative movement");
            Console.WriteLine("  ESC - Exit");
        }
        
        private void CreateShaders()
        {
            string vertexShaderSource = @"
#version 330 core
layout (location = 0) in vec3 aPos;
layout (location = 1) in vec2 aTexCoord;
layout (location = 2) in float aSide;
layout (location = 3) in float aDistance;

out vec2 TexCoord;
out float Side;
out float Distance;
out float FogIntensity;

void main()
{
    gl_Position = vec4(aPos, 1.0);
    TexCoord = aTexCoord;
    Side = aSide;
    Distance = aDistance;
    FogIntensity = 1.0 - min(aDistance / 15.0, 1.0);
}
";

            string fragmentShaderSource = @"
#version 330 core
in vec2 TexCoord;
in float Side;
in float Distance;
in float FogIntensity;

out vec4 FragColor;

uniform sampler2D wallTexture;

void main()
{
    vec4 texColor = texture(wallTexture, TexCoord);
    
    // Darken one side of walls for pseudo-lighting
    float sideFactor = Side > 0.5 ? 0.7 : 1.0;
    
    // Apply fog based on distance
    vec3 fogColor = vec3(0.1, 0.1, 0.1);
    vec3 finalColor = mix(fogColor, texColor.rgb * sideFactor, FogIntensity);
    
    FragColor = vec4(finalColor, 1.0);
}
";

            uint vertexShader = CompileShader(vertexShaderSource, GLEnum.VertexShader);
            uint fragmentShader = CompileShader(fragmentShaderSource, GLEnum.FragmentShader);
            
            _shaderProgram = _gl.CreateProgram();
            _gl.AttachShader(_shaderProgram, vertexShader);
            _gl.AttachShader(_shaderProgram, fragmentShader);
            _gl.LinkProgram(_shaderProgram);
            
            _gl.DetachShader(_shaderProgram, vertexShader);
            _gl.DetachShader(_shaderProgram, fragmentShader);
            _gl.DeleteShader(vertexShader);
            _gl.DeleteShader(fragmentShader);
            
            // Check link status
            int success;
            _gl.GetProgram(_shaderProgram, GLEnum.LinkStatus, out success);
            if (success == 0)
            {
                string infoLog = _gl.GetProgramInfoLog(_shaderProgram);
                Console.WriteLine($"Shader program link failed: {infoLog}");
            }
        }
        
        private uint CompileShader(string source, GLEnum type)
        {
            uint shader = _gl.CreateShader(type);
            _gl.ShaderSource(shader, source);
            _gl.CompileShader(shader);
            
            int success;
            _gl.GetShader(shader, GLEnum.CompileStatus, out success);
            if (success == 0)
            {
                string infoLog = _gl.GetShaderInfoLog(shader);
                Console.WriteLine($"{type} shader compilation failed: {infoLog}");
            }
            
            return shader;
        }
        
        private void GenerateTexture()
        {
            // Create a simple brick-like texture
            byte[] textureData = new byte[64 * 64 * 3];
            Random rand = new(42);
            
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    int idx = (y * 64 + x) * 3;
                    
                    // Brick pattern
                    bool isMortar = (x % 16 < 2) || (y % 8 < 2);
                    
                    if (isMortar)
                    {
                        // Mortar color (gray)
                        textureData[idx] = 80;
                        textureData[idx + 1] = 80;
                        textureData[idx + 2] = 80;
                    }
                    else
                    {
                        // Brick color (reddish-brown with variation)
                        byte baseR = (byte)(139 + rand.Next(-20, 20));
                        byte baseG = (byte)(69 + rand.Next(-15, 15));
                        byte baseB = (byte)(19 + rand.Next(-10, 10));
                        
                        textureData[idx] = baseR;
                        textureData[idx + 1] = baseG;
                        textureData[idx + 2] = baseB;
                    }
                }
            }
            
            _texture = _gl.GenTexture();
            _gl.BindTexture(GLEnum.Texture2D, _texture);
            _gl.TexImage2D(GLEnum.Texture2D, 0, InternalFormat.Rgb, 64, 64, 0, PixelFormat.Rgb, PixelType.UnsignedByte, textureData);
            
            // Set texture parameters
            _gl.TexParameter(GLEnum.Texture2D, GLEnum.TextureMinFilter, (int)GLEnum.Nearest);
            _gl.TexParameter(GLEnum.Texture2D, GLEnum.TextureMagFilter, (int)GLEnum.Nearest);
            _gl.TexParameter(GLEnum.Texture2D, GLEnum.TextureWrapS, (int)GLEnum.Repeat);
            _gl.TexParameter(GLEnum.Texture2D, GLEnum.TextureWrapT, (int)GLEnum.Repeat);
        }
        
        private void OnUpdate(double deltaTime)
        {
            // Handle input
            float moveAmount = (float)deltaTime * MoveSpeed;
            float rotAmount = (float)deltaTime * RotSpeed;
            
            // Rotation
            if (_keys[(int)Silk.NET.Input.Key.A] || _keys[(int)Silk.NET.Input.Key.Left])
                _playerAngle += rotAmount;
            if (_keys[(int)Silk.NET.Input.Key.D] || _keys[(int)Silk.NET.Input.Key.Right])
                _playerAngle -= rotAmount;
            
            // Movement
            float newX = _playerPos.X;
            float newY = _playerPos.Y;
            
            if (_keys[(int)Silk.NET.Input.Key.W] || _keys[(int)Silk.NET.Input.Key.Up])
            {
                newX += MathF.Cos(_playerAngle) * moveAmount;
                newY += MathF.Sin(_playerAngle) * moveAmount;
            }
            if (_keys[(int)Silk.NET.Input.Key.S] || _keys[(int)Silk.NET.Input.Key.Down])
            {
                newX -= MathF.Cos(_playerAngle) * moveAmount;
                newY -= MathF.Sin(_playerAngle) * moveAmount;
            }
            
            // Collision detection
            int mapX = (int)newX;
            int mapY = (int)newY;
            
            if (mapX >= 0 && mapX < 16 && mapY >= 0 && mapY < 16)
            {
                if (_map[mapY, mapX] == 0)
                {
                    _playerPos.X = newX;
                    _playerPos.Y = newY;
                }
            }
            
            // ESC to exit
            if (_keys[(int)Silk.NET.Input.Key.Escape])
                _window.Close();
        }
        
        private void OnRender(double deltaTime)
        {
            _gl.Clear((uint)GLEnum.ColorBufferBit | (uint)GLEnum.DepthBufferBit);
            
            // Perform raycasting and generate geometry
            CastRays();
            
            if (_vertices.Count > 0)
            {
                // Setup VAO/VBO/EBO
                if (_vao == 0)
                {
                    _vao = _gl.GenVertexArray();
                    _vbo = _gl.GenBuffer();
                    _ebo = _gl.GenBuffer();
                    
                    _gl.BindVertexArray(_vao);
                    
                    _gl.BindBuffer(GLEnum.ArrayBuffer, _vbo);
                    _gl.BufferData(GLEnum.ArrayBuffer, 
                        (nuint)(_vertices.Count * sizeof(Vertex)), 
                        System.Runtime.InteropServices.MemoryMarshal.Cast<Vertex, byte>(_vertices.ToArray()), 
                        GLEnum.StaticDraw);
                    
                    _gl.BindBuffer(GLEnum.ElementArrayBuffer, _ebo);
                    _gl.BufferData(GLEnum.ElementArrayBuffer, 
                        (nuint)(_indices.Count * sizeof(uint)), 
                        System.Runtime.InteropServices.MemoryMarshal.Cast<uint, byte>(_indices.ToArray()), 
                        GLEnum.StaticDraw);
                    
                    // Position attribute
                    _gl.VertexAttribPointer(0, 3, GLEnum.Float, false, (uint)sizeof(Vertex), (void*)0);
                    _gl.EnableVertexAttribArray(0);
                    
                    // TexCoord attribute
                    _gl.VertexAttribPointer(1, 2, GLEnum.Float, false, (uint)sizeof(Vertex), (void*)(3 * sizeof(float)));
                    _gl.EnableVertexAttribArray(1);
                    
                    // Side attribute
                    _gl.VertexAttribPointer(2, 1, GLEnum.Float, false, (uint)sizeof(Vertex), (void*)(5 * sizeof(float)));
                    _gl.EnableVertexAttribArray(2);
                    
                    // Distance attribute
                    _gl.VertexAttribPointer(3, 1, GLEnum.Float, false, (uint)sizeof(Vertex), (void*)(6 * sizeof(float)));
                    _gl.EnableVertexAttribArray(3);
                }
                else
                {
                    // Update buffer data
                    _gl.BindBuffer(GLEnum.ArrayBuffer, _vbo);
                    _gl.BufferSubData(GLEnum.ArrayBuffer, IntPtr.Zero, 
                        (nuint)(_vertices.Count * sizeof(Vertex)), 
                        System.Runtime.InteropServices.MemoryMarshal.Cast<Vertex, byte>(_vertices.ToArray()));
                    
                    _gl.BindBuffer(GLEnum.ElementArrayBuffer, _ebo);
                    _gl.BufferSubData(GLEnum.ElementArrayBuffer, IntPtr.Zero, 
                        (nuint)(_indices.Count * sizeof(uint)), 
                        System.Runtime.InteropServices.MemoryMarshal.Cast<uint, byte>(_indices.ToArray()));
                }
                
                // Use shader and texture
                _gl.UseProgram(_shaderProgram);
                _gl.ActiveTexture(GLEnum.Texture0);
                _gl.BindTexture(GLEnum.Texture2D, _texture);
                int texLoc = _gl.GetUniformLocation(_shaderProgram, "wallTexture");
                _gl.Uniform1(texLoc, 0);
                
                // Draw
                _gl.BindVertexArray(_vao);
                _gl.DrawElements(GLEnum.Triangles, (uint)_indices.Count, GLEnum.UnsignedInt, null);
            }
            
            // Clear for next frame
            _vertices.Clear();
            _indices.Clear();
        }
        
        private struct Vertex
        {
            public Vector3 Position;
            public Vector2 TexCoord;
            public float Side;
            public float Distance;
            
            public Vertex(Vector3 pos, Vector2 tex, float side, float dist)
            {
                Position = pos;
                TexCoord = tex;
                Side = side;
                Distance = dist;
            }
        }
        
        private void CastRays()
        {
            int numRays = ScreenWidth;
            float rayAngleStep = FOV / numRays;
            
            for (int ray = 0; ray < numRays; ray++)
            {
                float rayAngle = _playerAngle + FOV / 2.0f - ray * rayAngleStep;
                
                // Normalize angle
                while (rayAngle < 0) rayAngle += 2 * MathF.PI;
                while (rayAngle >= 2 * MathF.PI) rayAngle -= 2 * MathF.PI;
                
                // DDA algorithm
                float rayDirX = MathF.Cos(rayAngle);
                float rayDirY = MathF.Sin(rayAngle);
                
                int mapX = (int)_playerPos.X;
                int mapY = (int)_playerPos.Y;
                
                float deltaDistX = MathF.Abs(1.0f / rayDirX);
                float deltaDistY = MathF.Abs(1.0f / rayDirY);
                
                float stepX = rayDirX > 0 ? 1 : -1;
                float stepY = rayDirY > 0 ? 1 : -1;
                
                float sideDistX, sideDistY;
                
                if (rayDirX > 0)
                    sideDistX = (mapX + 1 - _playerPos.X) * deltaDistX;
                else
                    sideDistX = (_playerPos.X - mapX) * deltaDistX;
                
                if (rayDirY > 0)
                    sideDistY = (mapY + 1 - _playerPos.Y) * deltaDistY;
                else
                    sideDistY = (_playerPos.Y - mapY) * deltaDistY;
                
                bool hit = false;
                bool hitVertical = false;
                int hitSide = 0;
                
                while (!hit && mapX >= 0 && mapX < 16 && mapY >= 0 && mapY < 16)
                {
                    if (sideDistX < sideDistY)
                    {
                        sideDistX += deltaDistX;
                        mapX += (int)stepX;
                        hitVertical = true;
                        hitSide = stepX > 0 ? 1 : 0;
                    }
                    else
                    {
                        sideDistY += deltaDistY;
                        mapY += (int)stepY;
                        hitVertical = false;
                        hitSide = stepY > 0 ? 1 : 0;
                    }
                    
                    if (mapX >= 0 && mapX < 16 && mapY >= 0 && mapY < 16 && _map[mapY, mapX] == 1)
                        hit = true;
                }
                
                if (hit)
                {
                    // Calculate perpendicular distance to avoid fisheye effect
                    float perpWallDist;
                    if (hitVertical)
                        perpWallDist = (mapX - _playerPos.X + (1 - stepX) / 2.0f) / rayDirX;
                    else
                        perpWallDist = (mapY - _playerPos.Y + (1 - stepY) / 2.0f) / rayDirY;
                    
                    // Calculate wall height
                    int lineHeight = (int)(ScreenHeight / perpWallDist);
                    int drawStart = -lineHeight / 2 + ScreenHeight / 2;
                    int drawEnd = lineHeight / 2 + ScreenHeight / 2;
                    
                    // Clamp to screen
                    if (drawStart < 0) drawStart = 0;
                    if (drawEnd >= ScreenHeight) drawEnd = ScreenHeight - 1;
                    
                    // Calculate texture coordinate
                    float wallX;
                    if (hitVertical)
                        wallX = _playerPos.Y + perpWallDist * rayDirY;
                    else
                        wallX = _playerPos.X + perpWallDist * rayDirX;
                    
                    wallX -= MathF.Floor(wallX);
                    
                    // Create two triangles for this wall slice
                    float xPixel = (float)ray / ScreenWidth * 2.0f - 1.0f;
                    float xPixelNext = (float)(ray + 1) / ScreenWidth * 2.0f - 1.0f;
                    
                    float yStartNorm = drawStart / (float)ScreenHeight * 2.0f - 1.0f;
                    float yEndNorm = drawEnd / (float)ScreenHeight * 2.0f - 1.0f;
                    
                    int baseVertex = _vertices.Count;
                    
                    // First triangle
                    _vertices.Add(new Vertex(new Vector3(xPixel, yEndNorm, -1), new Vector2(wallX, 1.0f), hitSide, perpWallDist));
                    _vertices.Add(new Vertex(new Vector3(xPixelNext, yStartNorm, -1), new Vector2(wallX + 1.0f/numRays, 0.0f), hitSide, perpWallDist));
                    _vertices.Add(new Vertex(new Vector3(xPixel, yStartNorm, -1), new Vector2(wallX, 0.0f), hitSide, perpWallDist));
                    
                    // Second triangle
                    _vertices.Add(new Vertex(new Vector3(xPixel, yEndNorm, -1), new Vector2(wallX, 1.0f), hitSide, perpWallDist));
                    _vertices.Add(new Vertex(new Vector3(xPixelNext, yEndNorm, -1), new Vector2(wallX + 1.0f/numRays, 1.0f), hitSide, perpWallDist));
                    _vertices.Add(new Vertex(new Vector3(xPixelNext, yStartNorm, -1), new Vector2(wallX + 1.0f/numRays, 0.0f), hitSide, perpWallDist));
                    
                    _indices.Add((uint)baseVertex);
                    _indices.Add((uint)baseVertex + 1);
                    _indices.Add((uint)baseVertex + 2);
                    _indices.Add((uint)baseVertex + 3);
                    _indices.Add((uint)baseVertex + 4);
                    _indices.Add((uint)baseVertex + 5);
                }
            }
        }
        
        private void OnClose()
        {
            _gl.DeleteProgram(_shaderProgram);
            if (_texture != 0) _gl.DeleteTexture(_texture);
            if (_vao != 0) _gl.DeleteVertexArray(_vao);
            if (_vbo != 0) _gl.DeleteBuffer(_vbo);
            if (_ebo != 0) _gl.DeleteBuffer(_ebo);
        }
        
        public void Dispose()
        {
            _window?.Dispose();
        }
    }
    
    class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("Starting DOOM-Style Dungeon Crawler...");
            var game = new DoomDungeonGame();
            game.Run();
        }
    }
}
