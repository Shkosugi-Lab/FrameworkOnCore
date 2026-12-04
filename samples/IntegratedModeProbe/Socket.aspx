<%@ Page Language="C#" AutoEventWireup="true" %>
<!DOCTYPE html>
<html>
<head>
    <title>Integrated mode probe: WebSocket</title>
</head>
<body>
    <!-- A WebSocket to Echo.ashx (HttpContext.AcceptWebSocketRequest, its subprotocol "probe"): what it answered, how it closed. -->
    <pre id="log">waiting</pre>
    <script>
        var lines = [];
        function show(line) { lines.push(line); document.getElementById('log').textContent = lines.join('\n'); }
        var url = (location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + location.pathname.replace(/Socket\.aspx$/i, 'Echo.ashx') + '?q=query';
        var socket = new WebSocket(url, ['probe', 'other']);
        socket.onopen = function () { show('open: protocol=' + socket.protocol); socket.send('hello'); };
        socket.onmessage = function (e) { show('message: ' + e.data); };
        socket.onerror = function () { show('error'); };
        socket.onclose = function (e) { show('close: code=' + e.code + ' reason=' + e.reason + ' clean=' + e.wasClean); };
    </script>
</body>
</html>
