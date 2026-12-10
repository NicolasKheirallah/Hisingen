- **Charging and history work now stops when asked, and live-stream handshakes cannot hang.**
  Home Assistant and Tibber connections time out when the server never answers, history loads
  abandon stale work instead of queueing behind it, the history writer sheds derived
  observations only at an extreme backlog, and command audit writes surface failures instead
  of dropping them silently.
