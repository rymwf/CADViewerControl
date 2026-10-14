using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Diagnostics;
using MAS.DxfViewer3D;


namespace Test
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private Stopwatch _stopwatch;
        private int _frameCount = 0;
        private long _lastTime = 0;
        private int _fps = 0;

        public MainWindow()
        {
            InitializeComponent();
            InitializeComponent();
            CADViewerControl.Init();
            CADViewerControl.Focus();

            _stopwatch = Stopwatch.StartNew();
            _lastTime = _stopwatch.ElapsedMilliseconds;
            CADViewerControl.Render += Update;

        }
        private void Update(TimeSpan dt)
        {
            _frameCount++;
            long currentTime = _stopwatch.ElapsedMilliseconds;
            long elapsed = currentTime - _lastTime;

            if (elapsed >= 1000) // 1秒
            {
                _fps = (int)(_frameCount * 1000.0 / elapsed);
                _frameCount = 0;
                _lastTime = currentTime;
            }
            Title = string.Format($"FPS: {_fps}");
        }

    }
}