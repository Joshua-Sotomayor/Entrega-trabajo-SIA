using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using uPLibrary.Networking.M2Mqtt;
using uPLibrary.Networking.M2Mqtt.Messages;
using MySql.Data.MySqlClient;

namespace WpfApp1
{
    public partial class MainWindow : Window
    {
        // Cliente MQTT
        private MqttClient mqttClient;
        private bool isConnected = false;

        // Temporizadores para automatización
        private Dictionary<string, DispatcherTimer> timersApagado = new Dictionary<string, DispatcherTimer>();
        private Dictionary<string, bool> estadoMovimiento = new Dictionary<string, bool>();

        // Base de datos MySQL
        private string dbConnectionString = "Server=127.0.0.1;Port=3306;Database=domotica;Uid=root;Pwd=27182;";

        // Colección de eventos
        private ObservableCollection<EventoLog> eventos = new ObservableCollection<EventoLog>();

        // Tópico base
        private const string BASE_TOPIC = "Domotica";

        // Mapeo de usuarios y contraseñas
        private Dictionary<string, string> credenciales = new Dictionary<string, string>
        {
            { "KevinAlexander", "12345678" },
            { "JoshuaSotomayor", "normasAPA123" },
            { "AugustoAscencio", "JennifermiqueiRda" },
            { "Chepe", "LicenciadasLover" },
            { "Isabella", "shorty01" }
        };

        public MainWindow()
        {
            InitializeComponent();
            InitializeSystem();
        }

        private void InitializeSystem()
        {
            listEventos.ItemsSource = eventos;
            InitializeDatabase();

            string[] zonasConSensor = { "Sala", "Porche" };
            foreach (var zona in zonasConSensor)
            {
                var timer = new DispatcherTimer();
                timer.Interval = TimeSpan.FromMinutes(5);
                timer.Tag = zona;
                timer.Tick += Timer_Apagado_Tick;
                timersApagado[zona] = timer;
                estadoMovimiento[zona] = false;
            }

            DispatcherTimer clockTimer = new DispatcherTimer();
            clockTimer.Interval = TimeSpan.FromSeconds(1);
            clockTimer.Tick += (s, e) => txtTime.Text = DateTime.Now.ToString("HH:mm:ss");
            clockTimer.Start();

            AgregarEvento("Sistema", "Sistema inicializado correctamente", "Sistema");
        }

        #region Base de Datos MySQL

        private void InitializeDatabase()
        {
            try
            {
                using (var connection = new MySqlConnection(dbConnectionString))
                {
                    connection.Open();

                    string createEventosTable = @"
                        CREATE TABLE IF NOT EXISTS Eventos (
                            Id INT AUTO_INCREMENT PRIMARY KEY,
                            Timestamp DATETIME DEFAULT CURRENT_TIMESTAMP,
                            Equipo VARCHAR(100) NOT NULL,
                            Accion VARCHAR(50) NOT NULL,
                            Origen VARCHAR(50) NOT NULL,
                            Zona VARCHAR(50) NOT NULL,
                            INDEX idx_zona (Zona),
                            INDEX idx_timestamp (Timestamp)
                        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;";

                    string createMedicionesTable = @"
                        CREATE TABLE IF NOT EXISTS Mediciones (
                            Id INT AUTO_INCREMENT PRIMARY KEY,
                            Timestamp DATETIME DEFAULT CURRENT_TIMESTAMP,
                            Zona VARCHAR(50) NOT NULL,
                            TipoSensor VARCHAR(50) NOT NULL,
                            Valor DECIMAL(10,2) NOT NULL,
                            INDEX idx_zona (Zona),
                            INDEX idx_timestamp (Timestamp)
                        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;";

                    using (var cmd = new MySqlCommand(createEventosTable, connection))
                    {
                        cmd.ExecuteNonQuery();
                    }

                    using (var cmd = new MySqlCommand(createMedicionesTable, connection))
                    {
                        cmd.ExecuteNonQuery();
                    }
                }

                AgregarEvento("Database", "Base de datos MySQL inicializada", "Sistema");
            }
            catch (MySqlException ex)
            {
                MessageBox.Show($"Error al inicializar base de datos MySQL: {ex.Message}",
                    "Error de Conexión MySQL", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void GuardarEvento(string equipo, string accion, string origen, string zona)
        {
            try
            {
                using (var connection = new MySqlConnection(dbConnectionString))
                {
                    connection.Open();
                    string query = "INSERT INTO Eventos (Equipo, Accion, Origen, Zona) VALUES (@equipo, @accion, @origen, @zona)";

                    using (var cmd = new MySqlCommand(query, connection))
                    {
                        cmd.Parameters.AddWithValue("@equipo", equipo);
                        cmd.Parameters.AddWithValue("@accion", accion);
                        cmd.Parameters.AddWithValue("@origen", origen);
                        cmd.Parameters.AddWithValue("@zona", zona);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error al guardar evento: {ex.Message}");
            }
        }

        private void GuardarMedicion(string zona, string tipoSensor, double valor)
        {
            try
            {
                using (var connection = new MySqlConnection(dbConnectionString))
                {
                    connection.Open();
                    string query = "INSERT INTO Mediciones (Zona, TipoSensor, Valor) VALUES (@zona, @tipo, @valor)";

                    using (var cmd = new MySqlCommand(query, connection))
                    {
                        cmd.Parameters.AddWithValue("@zona", zona);
                        cmd.Parameters.AddWithValue("@tipo", tipoSensor);
                        cmd.Parameters.AddWithValue("@valor", valor);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error al guardar medición: {ex.Message}");
            }
        }

        #endregion

        #region Conexión MQTT

        private void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            if (!isConnected)
            {
                ConnectToMQTT();
            }
            else
            {
                DisconnectFromMQTT();
            }
        }

        private void ConnectToMQTT()
        {
            try
            {
                string brokerIP = txtBrokerIP.Text.Trim();
                int port = int.Parse(txtPort.Text.Trim());
                string clientId = txtClientID.Text.Trim();

                string usuarioSelected = ((ComboBoxItem)cbUsuarios.SelectedItem)?.Content?.ToString() ?? "";
                string password = txtPassword.Password.Trim();

                if (string.IsNullOrWhiteSpace(brokerIP) || string.IsNullOrWhiteSpace(clientId))
                {
                    MessageBox.Show("Debe ingresar IP del broker y ClientID", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (string.IsNullOrWhiteSpace(usuarioSelected) || string.IsNullOrWhiteSpace(password))
                {
                    MessageBox.Show("Debe seleccionar un usuario e ingresar contraseña", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // Validar contraseña
                if (!credenciales.ContainsKey(usuarioSelected) || credenciales[usuarioSelected] != password)
                {
                    MessageBox.Show("Usuario o contraseña incorrectos", "Error de Autenticación", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                mqttClient = new MqttClient(brokerIP, port, false, null, null, MqttSslProtocols.None);
                mqttClient.MqttMsgPublishReceived += MqttClient_MqttMsgPublishReceived;

                mqttClient.Connect(clientId, usuarioSelected, password);

                if (mqttClient.IsConnected)
                {
                    isConnected = true;
                    txtConnectionStatus.Text = "Conectado";
                    txtConnectionStatus.Foreground = new SolidColorBrush(Colors.Green);
                    btnConnect.Content = "Desconectar";
                    btnConnect.Background = new SolidColorBrush(Color.FromRgb(231, 76, 60));

                    SubscribeToTopics();

                    AgregarEvento("MQTT", $"Conectado a {brokerIP}:{port} como {usuarioSelected}", "Sistema");
                    txtStatusBar.Text = $"Conectado - Usuario: {usuarioSelected}";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al conectar: {ex.Message}", "Error de Conexión", MessageBoxButton.OK, MessageBoxImage.Error);
                AgregarEvento("MQTT", $"Error de conexión: {ex.Message}", "Sistema");
            }
        }

        private void DisconnectFromMQTT()
        {
            if (mqttClient != null && mqttClient.IsConnected)
            {
                mqttClient.Disconnect();
                isConnected = false;
                txtConnectionStatus.Text = "Desconectado";
                txtConnectionStatus.Foreground = new SolidColorBrush(Color.FromRgb(231, 76, 60));
                btnConnect.Content = "Conectar";
                btnConnect.Background = new SolidColorBrush(Color.FromRgb(39, 174, 96));
                AgregarEvento("MQTT", "Desconectado del broker", "Sistema");
                txtStatusBar.Text = "Desconectado del broker MQTT";
            }
        }

        private void SubscribeToTopics()
        {
            try
            {
                // Tópicos según WhatsApp
                string[] topics = {
                    $"{BASE_TOPIC}/Cuarto1/#",
                    $"{BASE_TOPIC}/Cuarto2/#",
                    $"{BASE_TOPIC}/Cocina/#",
                    $"{BASE_TOPIC}/Porche/#",
                    $"{BASE_TOPIC}/Sala/#",
                    $"{BASE_TOPIC}/Patio/#"
                };

                foreach (var topic in topics)
                {
                    mqttClient.Subscribe(new[] { topic }, new[] { MqttMsgBase.QOS_LEVEL_AT_LEAST_ONCE });
                }

                AgregarEvento("MQTT", $"Suscrito a tópicos bajo '{BASE_TOPIC}/#'", "Sistema");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al suscribirse: {ex.Message}", "Error MQTT", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void MqttClient_MqttMsgPublishReceived(object sender, MqttMsgPublishEventArgs e)
        {
            string topic = e.Topic;
            string message = System.Text.Encoding.UTF8.GetString(e.Message);

            Dispatcher.Invoke(() =>
            {
                ProcessMQTTMessage(topic, message);
            });
        }

        private void ProcessMQTTMessage(string topic, string message)
        {
            string[] topicParts = topic.Split('/');
            if (topicParts.Length < 2) return;

            string zona = topicParts[1];
            string dispositivo = topicParts.Length > 2 ? topicParts[2] : "";

            if (dispositivo.ToLower() == "temperatura")
            {
                if (double.TryParse(message, out double temp))
                {
                    ActualizarTemperatura(zona, temp);
                    GuardarMedicion(zona, "temperatura", temp);
                    AgregarEvento($"Temp {zona}", $"{temp:F1}°C", "Sensor");
                }
            }
            else if (dispositivo.ToLower().Contains("luz"))
            {
                bool estado = message.ToUpper() == "ON" || message == "1";
                ActualizarEstadoLuz(zona, estado);
            }
            else if (dispositivo.ToLower().Contains("aa") || dispositivo.ToLower().Contains("aire"))
            {
                bool estado = message.ToUpper() == "ON" || message == "1";
                ActualizarEstadoAA(zona, estado);
            }
        }

        #endregion

        #region Control de Dispositivos

        private void ToggleLuz_Click(object sender, RoutedEventArgs e)
        {
            if (!isConnected)
            {
                MessageBox.Show("Debe conectarse al broker MQTT primero", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ToggleButton btn = sender as ToggleButton;
            string tag = btn.Tag.ToString();
            string[] parts = tag.Split('/');
            string zona = parts[0];
            bool estado = btn.IsChecked ?? false;

            PublishCommand($"{BASE_TOPIC}/{zona}/luz", estado ? "ON" : "OFF");

            string accion = estado ? "Encendido" : "Apagado";
            AgregarEvento($"Luz {zona}", accion, "Usuario Manual");
            GuardarEvento($"Luz_{zona}", accion, "Usuario", zona);

            ActualizarEstadisticas();
        }

        private void ToggleAA_Click(object sender, RoutedEventArgs e)
        {
            if (!isConnected)
            {
                MessageBox.Show("Debe conectarse al broker MQTT primero", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ToggleButton btn = sender as ToggleButton;
            string tag = btn.Tag.ToString();
            string[] parts = tag.Split('/');
            string zona = parts[0];
            bool estado = btn.IsChecked ?? false;

            PublishCommand($"{BASE_TOPIC}/{zona}/aa", estado ? "ON" : "OFF");

            string accion = estado ? "Encendido" : "Apagado";
            AgregarEvento($"AA {zona}", accion, "Usuario Manual");
            GuardarEvento($"AA_{zona}", accion, "Usuario", zona);

            ActualizarEstadisticas();
        }

        private void PublishCommand(string topic, string message)
        {
            if (mqttClient != null && mqttClient.IsConnected)
            {
                mqttClient.Publish(topic, System.Text.Encoding.UTF8.GetBytes(message),
                                  MqttMsgBase.QOS_LEVEL_AT_LEAST_ONCE, false);
            }
        }

        #endregion

        #region Automatización

        private void ProcesarMovimiento(string zona, bool presencia)
        {
            if (!timersApagado.ContainsKey(zona)) return;

            estadoMovimiento[zona] = presencia;

            if (presencia)
            {
                timersApagado[zona].Stop();
                PublishCommand($"{BASE_TOPIC}/{zona}/luz", "ON");
                AgregarEvento($"Luz {zona}", "Encendido por sensor", "Automatización");
                GuardarEvento($"Luz_{zona}", "Encendido", "Automatico_Sensor", zona);
                ActualizarUIMovimiento(zona, true);
                GuardarMedicion(zona, "movimiento", 1);
            }
            else
            {
                timersApagado[zona].Start();
                AgregarEvento($"Sensor {zona}", "Sin movimiento - temporizador iniciado", "Automatización");
                ActualizarUIMovimiento(zona, false);
                GuardarMedicion(zona, "movimiento", 0);
            }
        }

        private void Timer_Apagado_Tick(object sender, EventArgs e)
        {
            DispatcherTimer timer = sender as DispatcherTimer;
            string zona = timer.Tag.ToString();

            if (!estadoMovimiento[zona])
            {
                PublishCommand($"{BASE_TOPIC}/{zona}/luz", "OFF");
                AgregarEvento($"Luz {zona}", "Apagado por inactividad (5 min)", "Automatización");
                GuardarEvento($"Luz_{zona}", "Apagado", "Automatico_Temporizador", zona);
                timer.Stop();
            }
        }

        private void ActualizarUIMovimiento(string zona, bool presencia)
        {
            string texto = presencia ? "Sensor: ON" : "Sensor: OFF";
            SolidColorBrush color = presencia ? new SolidColorBrush(Colors.Green) : new SolidColorBrush(Colors.Gray);

            if (zona.ToLower() == "sala")
            {
                txtMovSala.Text = texto;
                txtMovSala.Foreground = color;
            }
        }

        #endregion

        #region Actualización UI

        private void ActualizarTemperatura(string zona, double temperatura)
        {
            string tempText = $"{temperatura:F1}°C";

            switch (zona.ToLower())
            {
                case "porche": txtTempPorche.Text = tempText; break;
                case "sala": txtTempSala.Text = tempText; break;
                case "cocina": txtTempCocina.Text = tempText; break;
                case "cuarto1": txtTempHab1.Text = tempText; break;
                case "cuarto2": txtTempHab2.Text = tempText; break;
            }
        }

        private void ActualizarEstadoLuz(string zona, bool encendido)
        {
            ToggleButton toggle = null;

            switch (zona.ToLower())
            {
                case "porche": toggle = toggleLuzPorche; break;
                case "sala": toggle = toggleLuzSala; break;
                case "cocina": toggle = toggleLuzCocina; break;
                case "cuarto1": toggle = toggleLuzHab1; break;
                case "cuarto2": toggle = toggleLuzHab2; break;
                case "bano": toggle = toggleLuzBano; break;
                case "patio": toggle = toggleLuzPatio; break;
            }

            if (toggle != null)
            {
                toggle.IsChecked = encendido;
                toggle.Background = encendido ? new SolidColorBrush(Color.FromRgb(241, 196, 15)) :
                                                new SolidColorBrush(Colors.LightGray);
            }

            ActualizarEstadisticas();
        }

        private void ActualizarEstadoAA(string zona, bool encendido)
        {
            ToggleButton toggle = null;

            switch (zona.ToLower())
            {
                case "porche": toggle = toggleAAPorche; break;
                case "sala": toggle = toggleAASala; break;
                case "cuarto1": toggle = toggleAAHab1; break;
                case "cuarto2": toggle = toggleAAHab2; break;
            }

            if (toggle != null)
            {
                toggle.IsChecked = encendido;
                toggle.Background = encendido ? new SolidColorBrush(Color.FromRgb(52, 152, 219)) :
                                                new SolidColorBrush(Colors.LightGray);
            }

            ActualizarEstadisticas();
        }

        private void ActualizarEstadisticas()
        {
            int lucesEncendidas = 0;
            int aasEncendidos = 0;

            if (toggleLuzPorche.IsChecked == true) lucesEncendidas++;
            if (toggleLuzSala.IsChecked == true) lucesEncendidas++;
            if (toggleLuzCocina.IsChecked == true) lucesEncendidas++;
            if (toggleLuzHab1.IsChecked == true) lucesEncendidas++;
            if (toggleLuzHab2.IsChecked == true) lucesEncendidas++;
            if (toggleLuzBano.IsChecked == true) lucesEncendidas++;
            if (toggleLuzPatio.IsChecked == true) lucesEncendidas++;

            if (toggleAAPorche.IsChecked == true) aasEncendidos++;
            if (toggleAASala.IsChecked == true) aasEncendidos++;
            if (toggleAAHab1.IsChecked == true) aasEncendidos++;
            if (toggleAAHab2.IsChecked == true) aasEncendidos++;

            txtStats.Text = $"Luces encendidas: {lucesEncendidas}\nAA encendidos: {aasEncendidos}\nEventos: {eventos.Count}";
        }

        #endregion

        #region Mouse

        private void Grid_MouseMove(object sender, MouseEventArgs e)
        {
            Point position = e.GetPosition(gridCasa);
            txtMousePos.Text = $"X: {position.X:F0}, Y: {position.Y:F0}";
        }

        private void Room_MouseEnter(object sender, MouseEventArgs e)
        {
            Border room = sender as Border;
            if (room != null)
            {
                string zona = room.Tag.ToString();
                txtHoverRoom.Text = $"Zona: {zona.ToUpper()}";
                room.Background = new SolidColorBrush(Color.FromRgb(189, 195, 199));
            }
        }

        private void Room_MouseLeave(object sender, MouseEventArgs e)
        {
            Border room = sender as Border;
            if (room != null)
            {
                txtHoverRoom.Text = "Zona: Ninguna";
                if (room.Tag.ToString() == "patio")
                    room.Background = new SolidColorBrush(Color.FromRgb(168, 230, 207));
                else
                    room.Background = new SolidColorBrush(Color.FromRgb(236, 240, 241));
            }
        }

        #endregion

        #region Utilidades

        private void AgregarEvento(string equipo, string mensaje, string origen)
        {
            eventos.Insert(0, new EventoLog
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                Equipo = equipo,
                Mensaje = $"[{equipo}] {mensaje} ({origen})",
                Origen = origen
            });

            if (eventos.Count > 100)
            {
                eventos.RemoveAt(eventos.Count - 1);
            }
        }

        #endregion
    }

    public class EventoLog
    {
        public string Timestamp { get; set; }
        public string Equipo { get; set; }
        public string Mensaje { get; set; }
        public string Origen { get; set; }
    }
}
