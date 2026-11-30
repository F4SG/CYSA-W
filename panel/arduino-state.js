export const isArduinoSession = (port, id) => /^COM\d+$/i.test(port ?? '') && /^[a-f0-9]{32}$/i.test(id ?? '');

function hasRecentReport(board, now) {
    const age = now - Date.parse(board?.timestamp);
    return board?.activo === true && !board.detenido && age >= -1000 && age <= 3000;
}

export function arduinoSessionFromReport(board, now = Date.now()) {
    if (!hasRecentReport(board, now) || !isArduinoSession(board.puerto, board.sesion)) return null;
    return {port: board.puerto, id: board.sesion, created: now};
}

const matchesSession = (session, board) =>
    Boolean(session && board && board.sesion === session.id && board.puerto === session.port);

export function hasCurrentArduinoLights(session, board, now = Date.now()) {
    return matchesSession(session, board) && hasRecentReport(board, now)
        && board.estado_controlador === 'conectado' && board.fase_actual !== 'INTERMITENTE';
}

export function currentArduinoCut(session, board, now = Date.now()) {
    return matchesSession(session, board) && hasRecentReport(board, now) ? board.corte : null;
}

export function arduinoCutStatus(board, cut) {
    if (board.fase_actual === 'INTERMITENTE')
        return 'El Arduino reportó una falla. Revisa el banco en el lanzador.';
    if (cut.restante_s > 0)
        return `Comunicación cortada · ${cut.restante_s} s para entrar al modo local seguro.`;
    if (board.modo_controlador === 'LOCAL_SEGURO' && board.plan_activo === 'LOCAL_SEGURO')
        return 'Plan local seguro activo en el Arduino. Para reconectar, pulsa Probar Arduino en el lanzador y vuelve a abrir el panel.';
    if (board.modo_controlador === 'LOCAL_SEGURO')
        return 'Modo local seguro. Esperando que termine el todo rojo para activar el plan de respaldo.';
    return 'Comunicación cortada. Esperando que el Arduino reporte el modo local seguro.';
}

export function hasCurrentSimulation(board, now = Date.now()) {
    return board?.simulado === true && hasRecentReport(board, now);
}

// La autorización sola no acredita ejecución ni una conexión física vigente.
export function integrationState(session, target, plans, board, now = Date.now()) {
    if (!session) return {kind: 'idle', text: 'Sin conexión física reciente. En el lanzador, pulsa Probar Arduino y continúa con la integración.'};
    if (board?.detenido && matchesSession(session, board))
        return {kind:'stopped', text:'Arduino detenido por el usuario. Los rojos quedan intermitentes; pulsa Reanudar Arduino en el lanzador para continuar.'};
    if (!matchesSession(session, board) || !hasRecentReport(board, now))
        return {kind: 'offline', text: 'Sin reporte reciente del Arduino de esta sesión. No se puede confirmar la aplicación.'};
    if (board.fase_actual === 'INTERMITENTE')
        return {kind: 'error', text: 'El MMU reportó una falla. Observa el rojo intermitente y revisa el registro del lanzador.'};
    if (board.estado_controlador !== 'conectado')
        return {kind: 'offline', text: 'Arduino en modo local; esperando conexión con el centro.'};
    if (!target) return {kind: 'ready', text: 'Arduino conectado. Elige una propuesta validada y autorízala con MFA.'};
    const plan = plans.find(row => row.id === target.id);
    if (['rechazado', 'caducado'].includes(plan?.estado_envio))
        return {kind: 'error', text: 'El plan no se aplicó: ' + (plan.detalle_envio || plan.estado_envio)};
    if (plan?.estado_envio === 'aplicado' && board.plan_activo === target.plan)
        return {kind: 'applied', text: 'Plan aplicado: recibo del controlador y plan activo coinciden. Compara las luces indicadas con los LEDs.'};
    if (plan?.estado_envio === 'aplicado')
        return {kind: 'changed', text: 'Existe un recibo de aplicación, pero ahora está activo otro plan. Revisa el plan actual.'};
    return {kind: 'waiting', text: 'Autorización registrada. Esperando envío y confirmación tras una transición segura (ámbar y todo rojo).'};
}
