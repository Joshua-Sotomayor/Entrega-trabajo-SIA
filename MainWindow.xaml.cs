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

        // Colección de eventos para el ListBox
        private ObservableCollection<EventoLog> eventos = new ObservableCollection<EventoLog>();

        // TÓPICOS MQTT EXACTOS
        private const string BASE_TOPIC = "Domotica";

        // Mapeo de zonas a tópicos exactos
        private Dictionary<string, string> zonaToTopic = new Dictionary<string, string>
        {
            { "porche", "Domotica/Porche" },
            { "sala", "Domotica/Sala" },
            { "cocina", "Domotica/Cocina" },
            { "habitacion1", "Domotica/Cuarto1" },
            { "habitacion2", "Domotica/Cuarto2" },
            { "patio", "Domotica/Patio" },
            { "bano", "Domotica/Bano" }
        };

        public MainWindow()
        {
            InitializeComponent();
            InitializeSystem();
        }

        private void InitializeSystem()
        {
            // Configurar ListBox de eventos
            listEventos.ItemsSource = eventos;

            // Inicializar base de datos
            InitializeDatabase();

            // Configurar temporizadores para cada zona con sensor de movimiento
            string[] zonasConSensor = { "sala", "porche" };
            foreach (var zona in zonasConSensor)
            {
                var timer = new DispatcherTimer();
                timer.Interval = TimeSpan.FromMinutes(5);
                timer.Tag = zona;
                timer.Tick += Timer_Apagado_Tick;
                timersApagado[zona] = timer;
                estadoMovimiento[zona] = false;
            }

            // Temporizador para actualizar hora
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
                AgregarEvento("Database", $"Error MySQL: {ex.Message}", "Sistema");
            }
            catch (Exception ex)
            {
                AgregarEvento("Database", $"Error: {ex.Message}", "Sistema");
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

        #region Conexión MQTT - CORREGIDO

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
                int port = int.Parse(txtPort.Text);
                string clientId = txtClientID.Text.Trim();

                // Validaciones
                if (string.IsNullOrEmpty(brokerIP))
                {
                    MessageBox.Show("Ingresa una IP de broker válida\n\nEjemplos:\n• localhost (si está en esta PC)\n• 172.20.10.2 (IP en red local)\n• test.mosquitto.org (broker público)",
                        "Error de Validación", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (string.IsNullOrEmpty(clientId))
                {
                    clientId = "DomoticoApp_" + Guid.NewGuid().ToString().Substring(0, 8);
                    txtClientID.Text = clientId;
                }

                AgregarEvento("MQTT", $"Conectando a {brokerIP}:{port}...", "Sistema");
                txtStatusBar.Text = $"Conectando a {brokerIP}:{port}...";

                // Crear cliente MQTT
                mqttClient = new MqttClient(brokerIP, port, false, null, null, MqttSslProtocols.None);

                // Suscribirse al evento de mensajes recibidos
                mqttClient.MqttMsgPublishReceived += MqttClient_MqttMsgPublishReceived;

                // Conectar con timeout de 10 segundos
                mqttClient.Connect(clientId, null, null, false, 10);

                if (mqttClient.IsConnected)
                {
                    isConnected = true;
                    txtConnectionStatus.Text = "Conectado";
                    txtConnectionStatus.Foreground = new SolidColorBrush(Colors.Green);
                    btnConnect.Content = "Desconectar";
                    btnConnect.Background = new SolidColorBrush(Color.FromRgb(231, 76, 60));

                    // Suscribirse a todos los tópicos
                    SubscribeToTopics();

                    AgregarEvento("MQTT", $"✓ Conectado exitosamente a {brokerIP}:{port}", "Sistema");
                    txtStatusBar.Text = $"Conectado a {brokerIP}:{port}";

                    MessageBox.Show($"Conexión exitosa al broker MQTT\n\nBroker: {brokerIP}:{port}\nCliente ID: {clientId}",
                        "Conexión Exitosa", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    throw new Exception("No se pudo establecer la conexión");
                }
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                string mensaje = $"No se puede conectar al broker MQTT\n\n" +
                                $"Broker: {txtBrokerIP.Text}:{txtPort.Text}\n\n" +
                                "Posibles causas:\n" +
                                "✗ El broker MQTT no está corriendo\n" +
                                "✗ La IP del broker es incorrecta\n" +
                                "✗ Firewall bloqueando el puerto 1883\n" +
                                "✗ No están en la misma red\n\n" +
                                "Soluciones:\n" +
                                "• Si el broker está en ESTA PC: usa 'localhost'\n" +
                                "• Verifica que Mosquitto esté corriendo\n" +
                                "• Prueba con broker público: test.mosquitto.org\n\n" +
                                $"Error técnico: {ex.Message}";

                MessageBox.Show(mensaje, "Error de Conexión al Broker", MessageBoxButton.OK, MessageBoxImage.Error);
                AgregarEvento("MQTT", $"✗ Error de socket: {ex.Message}", "Sistema");
                txtStatusBar.Text = "Error de conexión";
            }
            catch (FormatException)
            {
                MessageBox.Show("El puerto debe ser un número válido (usualmente 1883)",
                    "Error de Puerto", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error inesperado al conectar:\n\n{ex.Message}\n\nTipo: {ex.GetType().Name}",
                    "Error de Conexión", MessageBoxButton.OK, MessageBoxImage.Error);
                AgregarEvento("MQTT", $"✗ Error: {ex.Message}", "Sistema");
                txtStatusBar.Text = "Error de conexión";
            }
        }

        private void DisconnectFromMQTT()
        {
            try
            {
                if (mqttClient != null && mqttClient.IsConnected)
                {
                    mqttClient.Disconnect();
                }

                isConnected = false;
                txtConnectionStatus.Text = "Desconectado";
                txtConnectionStatus.Foreground = new SolidColorBrush(Color.FromRgb(231, 76, 60));
                btnConnect.Content = "Conectar";
                btnConnect.Background = new SolidColorBrush(Color.FromRgb(39, 174, 96));
                AgregarEvento("MQTT", "Desconectado del broker", "Sistema");
                txtStatusBar.Text = "Desconectado del broker MQTT";
            }
            catch (Exception ex)
            {
                AgregarEvento("MQTT", $"Error al desconectar: {ex.Message}", "Sistema");
            }
        }

        private void SubscribeToTopics()
        {
            try
            {
                // Tópicos exactos según tu sistema
                string[] topics = {
                    "Domotica/Cuarto2",
                    "Domotica/Cuarto1",
                    "Domotica/Cocina",
                    "Domotica/Porche",
                    "Domotica/Sala",
                    "Domotica/Patio",
                    "Domotica/Cuarto1/Temperatura",
                    "Domotica/Cuarto2/Temperatura",
                    "Domotica/Cocina/Temperatura",
                    "Domotica/Porche/Temperatura",
                    "Domotica/Sala/Temperatura",
                    "Domotica/Patio/Temperatura",
                    "Domotica/#"  // Suscripción wildcard a todos los subtópicos
                };

                byte[] qosLevels = topics.Select(t => MqttMsgBase.QOS_LEVEL_AT_LEAST_ONCE).ToArray();

                mqttClient.Subscribe(topics, qosLevels);

                AgregarEvento("MQTT", $"✓ Suscrito a {topics.Length} tópicos", "Sistema");

                foreach (var topic in topics.Take(6))
                {
                    AgregarEvento("MQTT", $"  → {topic}", "Suscripción");
                }
            }
            catch (Exception ex)
            {
                AgregarEvento("MQTT", $"Error al suscribirse: {ex.Message}", "Sistema");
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
            AgregarEvento("MQTT", $"📨 '{topic}' = '{message}'", "Recibido");

            string zona = "";

            // Mapear tópico a zona
            if (topic.Contains("Cuarto1"))
                zona = "habitacion1";
            else if (topic.Contains("Cuarto2"))
                zona = "habitacion2";
            else if (topic.Contains("Cocina"))
                zona = "cocina";
            else if (topic.Contains("Porche"))
                zona = "porche";
            else if (topic.Contains("Sala"))
                zona = "sala";
            else if (topic.Contains("Patio"))
                zona = "patio";

            // Procesar temperatura
            if (topic.Contains("/Temperatura"))
            {
                if (double.TryParse(message, out double temp))
                {
                    ActualizarTemperatura(zona, temp);
                    GuardarMedicion(zona, "temperatura", temp);
                }
            }
            // Procesar estado de luz (valores 1/0 o ON/OFF)
            else
            {
                bool estado = message == "1" || message.ToUpper() == "ON";
                ActualizarEstadoLuz(zona, estado);
            }
        }

        #endregion

        #region Control de Dispositivos

        private void ToggleLuz_Click(object sender, RoutedEventArgs e)
        {
            if (!isConnected)
            {
                MessageBox.Show("Debe conectarse al broker MQTT primero\n\nConfigura el broker y presiona 'Conectar'",
                    "No Conectado", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ToggleButton btn = sender as ToggleButton;
            string tag = btn.Tag.ToString();
            string[] parts = tag.Split('/');
            string zona = parts[0];
            bool estado = btn.IsChecked ?? false;

            if (zonaToTopic.ContainsKey(zona))
            {
                string topic = zonaToTopic[zona];
                string mensaje = estado ? "1" : "0";

                PublishCommand(topic, mensaje);

                string accion = estado ? "Encendido" : "Apagado";
                AgregarEvento($"💡 Luz {zona}", accion, "Usuario Manual");
                GuardarEvento($"Luz_{zona}", accion, "Usuario", zona);

                ActualizarEstadisticas();
            }
        }

        private void ToggleAA_Click(object sender, RoutedEventArgs e)
        {
            if (!isConnected)
            {
                MessageBox.Show("Debe conectarse al broker MQTT primero",
                    "No Conectado", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ToggleButton btn = sender as ToggleButton;
            string tag = btn.Tag.ToString();
            string[] parts = tag.Split('/');
            string zona = parts[0];
            bool estado = btn.IsChecked ?? false;

            if (zonaToTopic.ContainsKey(zona))
            {
                string topic = zonaToTopic[zona] + "/AA";
                string mensaje = estado ? "1" : "0";

                PublishCommand(topic, mensaje);

                string accion = estado ? "Encendido" : "Apagado";
                AgregarEvento($"❄️ AA {zona}", accion, "Usuario Manual");
                GuardarEvento($"AA_{zona}", accion, "Usuario", zona);

                ActualizarEstadisticas();
            }
        }

        private void PublishCommand(string topic, string message)
        {
            try
            {
                if (mqttClient != null && mqttClient.IsConnected)
                {
                    mqttClient.Publish(topic, System.Text.Encoding.UTF8.GetBytes(message),
                                      MqttMsgBase.QOS_LEVEL_AT_LEAST_ONCE, false);

                    AgregarEvento("MQTT", $"📤 Publicado '{message}' → '{topic}'", "Enviado");
                }
            }
            catch (Exception ex)
            {
                AgregarEvento("MQTT", $"Error al publicar: {ex.Message}", "Error");
            }
        }

        #endregion

        #region Automatización por Sensor de Movimiento

        private void ProcesarMovimiento(string zona, bool presencia)
        {
            if (!timersApagado.ContainsKey(zona)) return;

            estadoMovimiento[zona] = presencia;

            if (presencia)
            {
                timersApagado[zona].Stop();

                if (zonaToTopic.ContainsKey(zona))
                {
                    PublishCommand(zonaToTopic[zona], "1");
                }

                AgregarEvento($"👤 Sensor {zona}", "Movimiento detectado - Luz encendida", "Automatización");
                GuardarEvento($"Luz_{zona}", "Encendido", "Automatico_Sensor", zona);

                ActualizarUIMovimiento(zona, true);
                GuardarMedicion(zona, "movimiento", 1);
            }
            else
            {
                timersApagado[zona].Start();
                AgregarEvento($"👤 Sensor {zona}", "Sin movimiento - Timer 5 min", "Automatización");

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
                if (zonaToTopic.ContainsKey(zona))
                {
                    PublishCommand(zonaToTopic[zona], "0");
                }

                AgregarEvento($"⏱️ Timer {zona}", "Apagado por inactividad (5 min)", "Automatización");
                GuardarEvento($"Luz_{zona}", "Apagado", "Automatico_Temporizador", zona);

                timer.Stop();
            }
        }

        private void ActualizarUIMovimiento(string zona, bool presencia)
        {
            string texto = presencia ? "👤 Sensor: ON" : "Sensor: OFF";
            SolidColorBrush color = presencia ? new SolidColorBrush(Colors.Green) : new SolidColorBrush(Colors.Gray);

            switch (zona)
            {
                case "sala":
                    if (txtMovSala != null)
                    {
                        txtMovSala.Text = texto;
                        txtMovSala.Foreground = color;
                    }
                    break;
            }
        }

        #endregion

        #region Actualización de UI

        private void ActualizarTemperatura(string zona, double temperatura)
        {
            string tempText = $"{temperatura:F1}°C";

            switch (zona)
            {
                case "porche":
                    if (txtTempPorche != null) txtTempPorche.Text = tempText;
                    break;
                case "sala":
                    if (txtTempSala != null) txtTempSala.Text = tempText;
                    break;
                case "cocina":
                    if (txtTempCocina != null) txtTempCocina.Text = tempText;
                    break;
                case "habitacion1":
                    if (txtTempHab1 != null) txtTempHab1.Text = tempText;
                    break;
                case "habitacion2":
                    if (txtTempHab2 != null) txtTempHab2.Text = tempText;
                    break;
            }
        }

        private void ActualizarEstadoLuz(string zona, bool encendido)
        {
            ToggleButton toggle = null;

            switch (zona)
            {
                case "porche": toggle = toggleLuzPorche; break;
                case "sala": toggle = toggleLuzSala; break;
                case "cocina": toggle = toggleLuzCocina; break;
                case "habitacion1": toggle = toggleLuzHab1; break;
                case "habitacion2": toggle = toggleLuzHab2; break;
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

            switch (zona)
            {
                case "porche": toggle = toggleAAPorche; break;
                case "sala": toggle = toggleAASala; break;
                case "habitacion1": toggle = toggleAAHab1; break;
                case "habitacion2": toggle = toggleAAHab2; break;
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

            if (toggleLuzPorche?.IsChecked == true) lucesEncendidas++;
            if (toggleLuzSala?.IsChecked == true) lucesEncendidas++;
            if (toggleLuzCocina?.IsChecked == true) lucesEncendidas++;
            if (toggleLuzHab1?.IsChecked == true) lucesEncendidas++;
            if (toggleLuzHab2?.IsChecked == true) lucesEncendidas++;
            if (toggleLuzBano?.IsChecked == true) lucesEncendidas++;
            if (toggleLuzPatio?.IsChecked == true) lucesEncendidas++;

            if (toggleAAPorche?.IsChecked == true) aasEncendidos++;
            if (toggleAASala?.IsChecked == true) aasEncendidos++;
            if (toggleAAHab1?.IsChecked == true) aasEncendidos++;
            if (toggleAAHab2?.IsChecked == true) aasEncendidos++;

            if (txtStats != null)
            {
                txtStats.Text = $"💡 Luces: {lucesEncendidas}\n❄️ AA: {aasEncendidos}\n📊 Eventos: {eventos.Count}";
            }
        }

        #endregion

        #region Eventos del Mouse

        private void Grid_MouseMove(object sender, MouseEventArgs e)
        {
            if (gridCasa != null && txtMousePos != null)
            {
                Point position = e.GetPosition(gridCasa);
                txtMousePos.Text = $"📍 X: {position.X:F0}, Y: {position.Y:F0}";
            }
        }

        private void Room_MouseEnter(object sender, MouseEventArgs e)
        {
            Border room = sender as Border;
            if (room != null && txtHoverRoom != null)
            {
                string zona = room.Tag.ToString();
                txtHoverRoom.Text = $"🏠 Zona: {zona.ToUpper()}";
                room.Background = new SolidColorBrush(Color.FromRgb(189, 195, 199));
            }
        }

        private void Room_MouseLeave(object sender, MouseEventArgs e)
        {
            Border room = sender as Border;
            if (room != null && txtHoverRoom != null)
            {
                txtHoverRoom.Text = "🏠 Zona: Ninguna";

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

